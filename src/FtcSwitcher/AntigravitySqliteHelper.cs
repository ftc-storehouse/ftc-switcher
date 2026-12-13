using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency parameterized SQLite helper backed by Windows 10/11 built-in `winsqlite3.dll`.
/// </summary>
internal static class AntigravitySqliteHelper
{
    private const int OpenRO = 1, OpenRW = 2, OpenCreate = 4, OpenUri = 0x40, OpenNoMutex = 0x8000, Ok = 0, Row = 100, Done = 101;
    private static readonly IntPtr Transient = new(-1);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] fn, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, out IntPtr tail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr stmt, int idx, byte[] val, int nBytes, IntPtr dtor);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(IntPtr stmt, int col);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr stmt, int col);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void sqlite3_free(IntPtr ptr);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);

    public static void TryExecSql(string dbPath, string sql)
    {
        var db = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(Utf8Null(dbPath), out db, OpenRW, IntPtr.Zero) != Ok || db == IntPtr.Zero) return;
            sqlite3_busy_timeout(db, 1500);
            ExecSimple(db, sql);
        }
        catch { }
        finally { if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { } }
    }

    public static string? TryReadItem(string dbPath, string key)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return null;
        IntPtr db = IntPtr.Zero, stmt = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(Utf8Null(dbPath), out db, OpenRO, IntPtr.Zero) != Ok || db == IntPtr.Zero) return null;
            sqlite3_busy_timeout(db, 2000);
            if (sqlite3_prepare_v2(db, Utf8Null("SELECT value FROM ItemTable WHERE key = ?1 LIMIT 1;"), -1, out stmt, out _) != Ok || stmt == IntPtr.Zero) return null;
            var kb = Encoding.UTF8.GetBytes(key);
            if (sqlite3_bind_text(stmt, 1, kb, kb.Length, Transient) != Ok || sqlite3_step(stmt) != Row) return null;
            var ptr = sqlite3_column_text(stmt, 0);
            var n = sqlite3_column_bytes(stmt, 0);
            if (ptr == IntPtr.Zero || n <= 0) return string.Empty;
            var buf = new byte[n]; Marshal.Copy(ptr, buf, 0, n);
            return Encoding.UTF8.GetString(buf);
        }
        catch { return null; }
        finally
        {
            if (stmt != IntPtr.Zero) try { sqlite3_finalize(stmt); } catch { }
            if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
        }
    }

    public static bool TryReadConversationTelemetryBlobs(string dbPath, out List<(int StepIdx, byte[] MetadataBlob)> plannerSteps, out List<byte[]> genMetadataBlobs, bool readGenMetadata = true)
    {
        plannerSteps = []; genMetadataBlobs = [];
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return false;
        if (ReadTelemetryCore(dbPath, false, plannerSteps, genMetadataBlobs, readGenMetadata)) return true;
        plannerSteps.Clear(); genMetadataBlobs.Clear();
        return ReadTelemetryCore(dbPath, true, plannerSteps, genMetadataBlobs, readGenMetadata);
    }

    private static bool ReadTelemetryCore(string dbPath, bool immutable, List<(int, byte[])> steps, List<byte[]> gens, bool readGen)
    {
        var db = IntPtr.Zero;
        try
        {
            int flags = OpenRO | OpenNoMutex | (immutable ? OpenUri : 0);
            var target = immutable ? $"file:///{Uri.EscapeDataString(Path.GetFullPath(dbPath).Replace('\\', '/')).Replace("%2F", "/").Replace("%3A", ":")}?mode=ro&immutable=1" : dbPath;
            if (sqlite3_open_v2(Utf8Null(target), out db, flags, IntPtr.Zero) != Ok || db == IntPtr.Zero) return false;
            sqlite3_busy_timeout(db, 1500);
            ExecSimple(db, "PRAGMA query_only = ON;");

            var st = IntPtr.Zero;
            try
            {
                if (sqlite3_prepare_v2(db, Utf8Null("SELECT idx, metadata FROM steps WHERE step_type = 15;"), -1, out st, out _) != Ok || st == IntPtr.Zero) return false;
                while (true)
                {
                    var rc = sqlite3_step(st);
                    if (rc == Row) { var blob = ReadBlob(st, 1); if (blob.Length > 0) steps.Add(((int)Math.Max(0, sqlite3_column_int64(st, 0)), blob)); }
                    else if (rc == Done) break;
                    else return false;
                }
            }
            finally { if (st != IntPtr.Zero) try { sqlite3_finalize(st); } catch { } }

            if (readGen && steps.Count > 0)
            {
                var gs = IntPtr.Zero;
                try
                {
                    if (sqlite3_prepare_v2(db, Utf8Null("SELECT data FROM gen_metadata;"), -1, out gs, out _) == Ok && gs != IntPtr.Zero)
                        while (sqlite3_step(gs) == Row) { var b = ReadBlob(gs, 0); if (b.Length > 0) gens.Add(b); }
                }
                finally { if (gs != IntPtr.Zero) try { sqlite3_finalize(gs); } catch { } }
            }
            return true;
        }
        catch { return false; }
        finally { if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { } }
    }

    public static bool TryExecuteBatch(string dbPath, IEnumerable<(string Key, string? Value)> operations, out string error, bool createIfMissing = false)
    {
        error = string.Empty;
        var db = IntPtr.Zero;
        try
        {
            if (createIfMissing && Path.GetDirectoryName(dbPath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            var rc = sqlite3_open_v2(Utf8Null(dbPath), out db, createIfMissing ? (OpenRW | OpenCreate) : OpenRW, IntPtr.Zero);
            if (rc != Ok || db == IntPtr.Zero) { error = $"无法打开 SQLite 数据库 (rc={rc})"; return false; }
            sqlite3_busy_timeout(db, 2500);
            ExecSimple(db, "CREATE TABLE IF NOT EXISTS ItemTable (key TEXT UNIQUE ON CONFLICT REPLACE, value BLOB);");
            ExecSimple(db, "BEGIN IMMEDIATE;");
            try
            {
                foreach (var (k, v) in operations)
                {
                    if (!RunParamSql(db, v is null ? "DELETE FROM ItemTable WHERE key = ?1;" : "INSERT OR REPLACE INTO ItemTable (key, value) VALUES (?1, ?2);", k, v))
                        throw new IOException(v is null ? $"删除键 {k} 失败" : $"写入键 {k} 失败");
                }
                ExecSimple(db, "COMMIT;");
                return true;
            }
            catch (Exception ex) { try { ExecSimple(db, "ROLLBACK;"); } catch { } error = ex.Message; return false; }
        }
        catch (Exception ex) { error = ex.Message; return false; }
        finally { if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { } }
    }

    private static bool RunParamSql(IntPtr db, string sql, string key, string? val)
    {
        var stmt = IntPtr.Zero;
        try
        {
            if (sqlite3_prepare_v2(db, Utf8Null(sql), -1, out stmt, out _) != Ok || stmt == IntPtr.Zero) return false;
            var kb = Encoding.UTF8.GetBytes(key);
            if (sqlite3_bind_text(stmt, 1, kb, kb.Length, Transient) != Ok) return false;
            if (val is not null) { var vb = Encoding.UTF8.GetBytes(val); if (sqlite3_bind_text(stmt, 2, vb, vb.Length, Transient) != Ok) return false; }
            var rc = sqlite3_step(stmt);
            return rc is Done or Ok;
        }
        finally { if (stmt != IntPtr.Zero) try { sqlite3_finalize(stmt); } catch { } }
    }

    private static byte[] ReadBlob(IntPtr stmt, int col)
    {
        var n = sqlite3_column_bytes(stmt, col);
        var p = n > 0 ? sqlite3_column_blob(stmt, col) : IntPtr.Zero;
        if (p == IntPtr.Zero) return [];
        var buf = new byte[n]; Marshal.Copy(p, buf, 0, n);
        return buf;
    }

    private static void ExecSimple(IntPtr db, string sql)
    {
        if (sqlite3_exec(db, Utf8Null(sql), IntPtr.Zero, IntPtr.Zero, out var err) != Ok && err != IntPtr.Zero) sqlite3_free(err);
    }

    private static byte[] Utf8Null(string s) => Encoding.UTF8.GetBytes(s + "\0");
}
