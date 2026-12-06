using System.Runtime.InteropServices;
using System.Text;

namespace FtcSwitcher;

/// <summary>
/// Zero-dependency parameterized SQLite helper backed by Windows 10/11 built-in `winsqlite3.dll`
/// for reading and writing VS Code / Antigravity `state.vscdb` (`ItemTable`).
/// </summary>
internal static class AntigravitySqliteHelper
{
    private const int SqliteOpenReadOnly = 0x00000001;
    private const int SqliteOpenReadWrite = 0x00000002;
    private const int SqliteOpenCreate = 0x00000004;
    private const int SqliteOk = 0;
    private const int SqliteRow = 100;
    private const int SqliteDone = 101;
    private static readonly IntPtr SqliteTransient = new(-1);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filenameUtf8, out IntPtr ppDb, int flags, IntPtr zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSql, int nByte, out IntPtr ppStmt, out IntPtr pzTail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] valueUtf8, int nBytes, IntPtr destructor);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, byte[] sqlUtf8, IntPtr callback, IntPtr arg, out IntPtr errMsg);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr ptr);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    public static string? TryReadItem(string dbPath, string key)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return null;
        }

        var db = IntPtr.Zero;
        var stmt = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(ToUtf8Null(dbPath), out db, SqliteOpenReadOnly, IntPtr.Zero) != SqliteOk || db == IntPtr.Zero)
            {
                return null;
            }

            sqlite3_busy_timeout(db, 2000);
            var sql = Encoding.UTF8.GetBytes("SELECT value FROM ItemTable WHERE key = ?1 LIMIT 1;\0");
            if (sqlite3_prepare_v2(db, sql, -1, out stmt, out _) != SqliteOk || stmt == IntPtr.Zero)
            {
                return null;
            }

            var keyBytes = Encoding.UTF8.GetBytes(key);
            if (sqlite3_bind_text(stmt, 1, keyBytes, keyBytes.Length, SqliteTransient) != SqliteOk)
            {
                return null;
            }

            if (sqlite3_step(stmt) != SqliteRow)
            {
                return null;
            }

            var ptr = sqlite3_column_text(stmt, 0);
            var byteCount = sqlite3_column_bytes(stmt, 0);
            if (ptr == IntPtr.Zero || byteCount <= 0)
            {
                return string.Empty;
            }

            var buf = new byte[byteCount];
            Marshal.Copy(ptr, buf, 0, byteCount);
            return Encoding.UTF8.GetString(buf);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (stmt != IntPtr.Zero) try { sqlite3_finalize(stmt); } catch { }
            if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
        }
    }

    public static bool TryExecuteBatch(
        string dbPath,
        IEnumerable<(string Key, string? Value)> operations,
        out string error,
        bool createIfMissing = false)
    {
        error = string.Empty;
        var db = IntPtr.Zero;
        try
        {
            var dir = Path.GetDirectoryName(dbPath);
            if (createIfMissing && !string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var flags = createIfMissing ? (SqliteOpenReadWrite | SqliteOpenCreate) : SqliteOpenReadWrite;
            var rc = sqlite3_open_v2(ToUtf8Null(dbPath), out db, flags, IntPtr.Zero);
            if (rc != SqliteOk || db == IntPtr.Zero)
            {
                error = $"无法打开 SQLite 数据库 (rc={rc})";
                return false;
            }

            sqlite3_busy_timeout(db, 2500);
            ExecSimple(db, "CREATE TABLE IF NOT EXISTS ItemTable (key TEXT UNIQUE ON CONFLICT REPLACE, value BLOB);");
            ExecSimple(db, "BEGIN IMMEDIATE;");

            try
            {
                foreach (var (key, value) in operations)
                {
                    if (value is null)
                    {
                        if (!RunDelete(db, key))
                        {
                            throw new IOException($"删除键 {key} 失败");
                        }
                    }
                    else
                    {
                        if (!RunUpsert(db, key, value))
                        {
                            throw new IOException($"写入键 {key} 失败");
                        }
                    }
                }

                ExecSimple(db, "COMMIT;");
                return true;
            }
            catch (Exception ex)
            {
                try { ExecSimple(db, "ROLLBACK;"); } catch { }
                error = ex.Message;
                return false;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
        }
    }

    private static bool RunUpsert(IntPtr db, string key, string value)
    {
        var stmt = IntPtr.Zero;
        try
        {
            var sql = Encoding.UTF8.GetBytes("INSERT OR REPLACE INTO ItemTable (key, value) VALUES (?1, ?2);\0");
            if (sqlite3_prepare_v2(db, sql, -1, out stmt, out _) != SqliteOk || stmt == IntPtr.Zero)
            {
                return false;
            }

            var keyBytes = Encoding.UTF8.GetBytes(key);
            var valBytes = Encoding.UTF8.GetBytes(value);
            if (sqlite3_bind_text(stmt, 1, keyBytes, keyBytes.Length, SqliteTransient) != SqliteOk)
            {
                return false;
            }

            if (sqlite3_bind_text(stmt, 2, valBytes, valBytes.Length, SqliteTransient) != SqliteOk)
            {
                return false;
            }

            var rc = sqlite3_step(stmt);
            return rc == SqliteDone || rc == SqliteOk;
        }
        finally
        {
            if (stmt != IntPtr.Zero) try { sqlite3_finalize(stmt); } catch { }
        }
    }

    private static bool RunDelete(IntPtr db, string key)
    {
        var stmt = IntPtr.Zero;
        try
        {
            var sql = Encoding.UTF8.GetBytes("DELETE FROM ItemTable WHERE key = ?1;\0");
            if (sqlite3_prepare_v2(db, sql, -1, out stmt, out _) != SqliteOk || stmt == IntPtr.Zero)
            {
                return false;
            }

            var keyBytes = Encoding.UTF8.GetBytes(key);
            if (sqlite3_bind_text(stmt, 1, keyBytes, keyBytes.Length, SqliteTransient) != SqliteOk)
            {
                return false;
            }

            var rc = sqlite3_step(stmt);
            return rc == SqliteDone || rc == SqliteOk;
        }
        finally
        {
            if (stmt != IntPtr.Zero) try { sqlite3_finalize(stmt); } catch { }
        }
    }

    private static void ExecSimple(IntPtr db, string sql)
    {
        if (sqlite3_exec(db, ToUtf8Null(sql), IntPtr.Zero, IntPtr.Zero, out var errPtr) != SqliteOk && errPtr != IntPtr.Zero)
        {
            sqlite3_free(errPtr);
        }
    }

    private static byte[] ToUtf8Null(string value) => Encoding.UTF8.GetBytes(value + "\0");
}
