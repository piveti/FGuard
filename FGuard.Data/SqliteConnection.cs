using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace FGuard.Data;

// Windows supplies winsqlite3.dll. Each operation owns its connection.
internal sealed class SqliteConnection : IDisposable
{
    private const string Library = "winsqlite3.dll";
    private IntPtr db;
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr stmt, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int bytes, IntPtr destructor);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);

    public SqliteConnection(string path, bool readOnly = false, bool create = true)
    {
        int flags = (readOnly ? 1 : 2 | (create ? 4 : 0)) | 0x10000;
        int result = sqlite3_open_v2(path, out db, flags, IntPtr.Zero);
        if (result != 0)
        {
            var error = Error();
            Dispose();
            throw error;
        }
        sqlite3_busy_timeout(db, 5000);
    }

    private Exception Error() => new InvalidOperationException(
        Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) ?? "SQLite error");

    public List<string[]> Query(string sql, params string[] values)
    {
        if (sqlite3_prepare_v2(db, sql, -1, out var stmt, IntPtr.Zero) != 0)
            throw Error();
        try
        {
            for (int i = 0; i < values.Length; i++)
                if (sqlite3_bind_text(stmt, i + 1, values[i], -1, new IntPtr(-1)) != 0)
                    throw Error();
            var rows = new List<string[]>();
            int result;
            while ((result = sqlite3_step(stmt)) == 100)
            {
                var row = new string[sqlite3_column_count(stmt)];
                for (int i = 0; i < row.Length; i++)
                    row[i] = Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, i)) ?? "";
                rows.Add(row);
            }
            if (result != 101) throw Error();
            return rows;
        }
        finally { sqlite3_finalize(stmt); }
    }

    public void Dispose()
    {
        if (db != IntPtr.Zero) sqlite3_close_v2(db);
        db = IntPtr.Zero;
    }
}
