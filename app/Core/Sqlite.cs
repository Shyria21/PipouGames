using System.Runtime.InteropServices;
using System.Text;

namespace PipouGames.Core;

/// <summary>Lecture simple d'une base SQLite avec la bibliothèque fournie par Windows 10 et 11.</summary>
sealed class Sqlite : IDisposable
{
    const string Dll = "winsqlite3.dll";
    const int Row = 100, Done = 101, ReadWrite = 2;

    [DllImport(Dll)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport(Dll)] static extern int sqlite3_step(IntPtr statement);
    [DllImport(Dll)] static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(Dll)] static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Dll)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Dll)] static extern IntPtr sqlite3_errmsg(IntPtr db);

    readonly IntPtr _db;

    /// <remarks>Ouverture en écriture nécessaire pour relire le journal : à n'utiliser que sur une copie.</remarks>
    public Sqlite(string copy)
    {
        if (sqlite3_open_v2(Utf8(copy), out _db, ReadWrite, IntPtr.Zero) != 0)
        {
            sqlite3_close(_db);
            throw new InvalidDataException("Base illisible");
        }
    }

    public List<string?[]> Query(string sql, int columns)
    {
        if (sqlite3_prepare_v2(_db, Utf8(sql), -1, out var statement, IntPtr.Zero) != 0) throw Error();
        try
        {
            var rows = new List<string?[]>();
            int code;
            while ((code = sqlite3_step(statement)) == Row)
                rows.Add(Enumerable.Range(0, columns).Select(i => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i))).ToArray());
            if (code != Done) throw Error();
            return rows;
        }
        finally { sqlite3_finalize(statement); }
    }

    InvalidDataException Error() => new("Base illisible : " + Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)));
    static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");
    public void Dispose() => sqlite3_close(_db);
}
