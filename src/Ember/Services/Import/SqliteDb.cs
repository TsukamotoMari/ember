using System.IO;
using System.Runtime.InteropServices;

namespace Ember.Services.Import;

/// <summary>
/// Minimal read-only SQLite access through winsqlite3.dll, which ships with Windows 10+.
/// Avoids bundling a SQLite package for the few queries the importer needs.
/// </summary>
internal sealed class SqliteDb : IDisposable
{
    private const int OpenReadWrite = 0x2; // the file is our private temp copy; RW lets SQLite replay a WAL/journal
    private const int OpenUri = 0x40;
    private const int Row = 100;
    private const int Done = 101;
    private const int NullType = 5;

    private IntPtr _db;

    private SqliteDb(IntPtr db) => _db = db;

    public static SqliteDb Open(string path)
    {
        var rc = sqlite3_open_v2(Utf8(path), out var db, OpenReadWrite | OpenUri, IntPtr.Zero);
        if (rc != 0)
        {
            var message = db != IntPtr.Zero ? Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) : $"error {rc}";
            if (db != IntPtr.Zero) sqlite3_close_v2(db);
            throw new SqliteException(message ?? $"error {rc}");
        }
        return new SqliteDb(db);
    }

    /// <summary>Runs a query and maps each row. The reader is only valid inside <paramref name="map"/>.</summary>
    public List<T> Query<T>(string sql, Func<Reader, T> map, CancellationToken cancel = default)
    {
        if (sqlite3_prepare_v2(_db, Utf8(sql), -1, out var stmt, IntPtr.Zero) != 0)
            throw new SqliteException(Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "prepare failed");
        try
        {
            var results = new List<T>();
            var reader = new Reader(stmt);
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                var rc = sqlite3_step(stmt);
                if (rc == Done) return results;
                if (rc != Row) throw new SqliteException(Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? $"step error {rc}");
                results.Add(map(reader));
            }
        }
        finally
        {
            sqlite3_finalize(stmt);
        }
    }

    public void Dispose()
    {
        if (_db == IntPtr.Zero) return;
        sqlite3_close_v2(_db);
        _db = IntPtr.Zero;
    }

    public readonly struct Reader(IntPtr stmt)
    {
        public string? Text(int column) =>
            sqlite3_column_type(stmt, column) == NullType ? null : Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, column));

        public long Int64(int column) => sqlite3_column_int64(stmt, column);
    }

    private static byte[] Utf8(string s) => System.Text.Encoding.UTF8.GetBytes(s + "\0");

    [DllImport("winsqlite3.dll")] private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport("winsqlite3.dll")] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr stmt, IntPtr tail);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_column_type(IntPtr stmt, int column);
    [DllImport("winsqlite3.dll")] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);
    [DllImport("winsqlite3.dll")] private static extern long sqlite3_column_int64(IntPtr stmt, int column);
}

internal sealed class SqliteException(string message) : Exception(message);

/// <summary>
/// Private copy of a database another browser may hold open. Copies the main file plus any rollback
/// journal / WAL so SQLite sees a consistent state; the copy is deleted on dispose.
/// </summary>
internal sealed class TempDatabaseCopy : IDisposable
{
    private readonly string _dir;

    private TempDatabaseCopy(string dir, string path)
    {
        _dir = dir;
        Path = path;
    }

    public string Path { get; }

    /// <summary>Returns null (with a user-facing reason) when the file is exclusively locked or unreadable.</summary>
    public static TempDatabaseCopy? TryCreate(string source, out string? error)
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Ember-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var target = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(source));
        try
        {
            CopyShared(source, target);
            foreach (var suffix in new[] { "-journal", "-wal" })
                if (File.Exists(source + suffix)) CopyShared(source + suffix, target + suffix);
            error = null;
            return new TempDatabaseCopy(dir, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Directory.Delete(dir, recursive: true);
            error = ex is UnauthorizedAccessException ? "access denied" : "the file is locked";
            return null;
        }
    }

    // FileShare.ReadWrite|Delete lets us read files the owning browser has open for writing.
    private static void CopyShared(string from, string to)
    {
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output, 1 << 20);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: it's in %TEMP%, which Windows cleans up.
        }
    }
}
