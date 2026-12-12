using System.Runtime.InteropServices;

namespace TraceDesk.Core;

// The journal uses the SQLite library provided by the operating system.
internal sealed class JournalDatabase : IDisposable
{
    private const string Library = "winsqlite3";
    private const int Row = 100, Done = 101;
    private nint handle;
    private static readonly nint Transient = -1;

    static JournalDatabase()
    {
        if (OperatingSystem.IsWindows()) return;
        NativeLibrary.SetDllImportResolver(typeof(JournalDatabase).Assembly, (name, _, _) =>
        {
            if (name != Library) return 0;
            string path = OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib" : "libsqlite3.so.0";
            return NativeLibrary.Load(path);
        });
    }

    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string path, out nint db);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_close_v2(nint db);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern nint sqlite3_errmsg16(nint db);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare16_v2(nint db, [MarshalAs(UnmanagedType.LPWStr)] string sql, int bytes, out nint statement, nint tail);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_finalize(nint stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_step(nint stmt);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(nint stmt, int index, long value);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_bind_blob(nint stmt, int index, byte[] value, int length, nint lifetime);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(nint stmt, int index);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern nint sqlite3_column_blob(nint stmt, int index);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(nint stmt, int index);

    internal JournalDatabase(string path, bool readOnly = false, int busyTimeout = 5000)
    {
        try
        {
            Check(readOnly ? sqlite3_open_v2(path, out handle, 1, 0) : sqlite3_open16(path, out handle));
            Check(sqlite3_busy_timeout(handle, busyTimeout));
        }
        catch { Dispose(); throw; }
    }

    private void Check(int result)
    {
        if (result != 0) throw new IOException("Ошибка базы журнала: " + Marshal.PtrToStringUni(sqlite3_errmsg16(handle)));
    }

    internal sealed class Statement : IDisposable
    {
        private readonly JournalDatabase db;
        private nint stmt;
        internal Statement(JournalDatabase db, string sql, object[] args)
        {
            this.db = db;
            ObjectDisposedException.ThrowIf(db.handle == 0, db);
            db.Check(sqlite3_prepare16_v2(db.handle, sql, -1, out stmt, 0));
            try
            {
                for (int i = 0; i < args.Length; i++)
                    db.Check(args[i] is byte[] data ? sqlite3_bind_blob(stmt, i+1, data, data.Length, Transient) :
                        sqlite3_bind_int64(stmt, i+1, Convert.ToInt64(args[i])));
            }
            catch { Dispose(); throw; }
        }
        internal bool Next()
        {
            int rc = sqlite3_step(stmt);
            if (rc == Row) return true;
            if (rc != Done) db.Check(rc);
            return false;
        }
        internal long Number(int column) => sqlite3_column_int64(stmt, column);
        internal byte[] Bytes(int column)
        {
            var ptr = sqlite3_column_blob(stmt, column);
            int length = sqlite3_column_bytes(stmt, column);
            var data = new byte[length];
            if (length > 0) Marshal.Copy(ptr, data, 0, length);
            return data;
        }
        public void Dispose() { if (stmt != 0) { sqlite3_finalize(stmt); stmt=0; } }
    }
    internal Statement Query(string sql, params object[] args) => new(this, sql, args);
    internal void Execute(string sql, params object[] args)
    {
        using var stmt = Query(sql, args);
        while (stmt.Next()) { }
    }
    internal long Number(string sql, params object[] args)
    {
        using var stmt = Query(sql, args);
        return stmt.Next() ? stmt.Number(0) : 0;
    }
    internal T Write<T>(Func<T> action)
    {
        Execute("BEGIN IMMEDIATE");
        try { var result = action(); Execute("COMMIT"); return result; }
        catch { Execute("ROLLBACK"); throw; }
    }
    public void Dispose() { if(handle != 0) { sqlite3_close_v2(handle); handle=0; } }
}
