using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CanvasDesktop.Tests;

internal static class ConversationFixture
{
    internal static void CreateCodex(string root, Guid card, string folder, string id)
    {
        var path = Path.Combine(root, card.ToString("N"), ".codex", "state_5.sqlite");
        Execute(path, $"""
            CREATE TABLE IF NOT EXISTS threads(id TEXT, title TEXT, updated_at INTEGER, cwd TEXT,
                archived INTEGER, agent_path TEXT, rollout_path TEXT);
            INSERT INTO threads VALUES ('{id}', 'Example', 1700000000, '{folder.Replace("'", "''")}', 0, NULL,
                '{Path.GetDirectoryName(path)!.Replace("'", "''")}\sessions\entry.jsonl');
            """);
    }

    internal static void Execute(string path, string sql)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        int result = sqlite3_open(path, out var db);
        try
        {
            if (result != 0 || sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new IOException("Unable to create fixture.");
        }
        finally { if (db != IntPtr.Zero) sqlite3_close(db); }
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        IntPtr callback, IntPtr data, IntPtr error);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);
}
