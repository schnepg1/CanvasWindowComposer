using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CanvasDesktop.Agent;

/// <summary>Read provider indexes with the SQLite shipped by Windows. Only a staged copy is writable.</summary>
internal static class ConversationDatabase
{
    internal static void Query(string file, string sql, Action<IntPtr> row, params string[] parameters)
        => Run(file, sql, row, parameters);

    internal static void RebaseCodexIndex(string file, string home)
    {
        // A recovery copy may have come from another path. Reconstruct only the path suffix
        // inside the sessions directory, preserving extended Windows path support.
        Run(file, """
            UPDATE threads SET rollout_path = ?1 || substr(rollout_path, instr(lower(rollout_path), '\sessions\'))
            WHERE instr(lower(rollout_path), '\sessions\') > 0
            """, null, [home]);
    }

    private static void Run(string file, string sql, Action<IntPtr>? row, string[] parameters)
    {
        const int readOnly = 1, readWrite = 2, sqliteRow = 100, done = 101;
        var result = sqlite3_open_v2(file, out var db, row == null ? readWrite : readOnly, IntPtr.Zero);
        IntPtr statement = IntPtr.Zero;
        try
        {
            Check(result);
            Check(sqlite3_prepare_v2(db, sql, -1, out statement, IntPtr.Zero));
            for (int i = 0; i < parameters.Length; ++i)
                Check(sqlite3_bind_text(statement, i + 1, parameters[i], -1, new IntPtr(-1)));
            while ((result = sqlite3_step(statement)) == sqliteRow)
                row?.Invoke(statement);
            if (result != done) throw new IOException("Unable to read the conversation index.");
        }
        finally
        {
            if (statement != IntPtr.Zero) sqlite3_finalize(statement);
            if (db != IntPtr.Zero) sqlite3_close(db);
        }
    }

    internal static string Text(IntPtr statement, int column) =>
        Marshal.PtrToStringUTF8(sqlite3_column_text(statement, column)) ?? "";

    private static void Check(int result)
    {
        if (result != 0) throw new IOException("The conversation index is unavailable or incompatible.");
    }

    private const string Library = "winsqlite3.dll";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        int length, out IntPtr statement, IntPtr tail);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value,
        int length, IntPtr destructor);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);
}
