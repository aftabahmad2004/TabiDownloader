using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Tabi.Core;

/// <summary>SQLite storage through the copy of SQLite built into Windows 10/11 (no NuGet package).</summary>
public sealed class Store : IDisposable
{
    private const string Lib = "tabisqlite";
    private readonly nint _db;
    private readonly Lock _gate = new();

    static Store() => NativeLibrary.SetDllImportResolver(typeof(Store).Assembly, (name, _, _) =>
        name == Lib ? NativeLibrary.Load(OperatingSystem.IsWindows() ? "winsqlite3.dll" : "libsqlite3.so.0") : 0);

    public Store(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Check(sqlite3_open(path, out _db));
        Execute("PRAGMA journal_mode=WAL");
        Execute("CREATE TABLE IF NOT EXISTS downloads(id TEXT PRIMARY KEY, data TEXT NOT NULL)");
        Execute("CREATE TABLE IF NOT EXISTS settings(id TEXT PRIMARY KEY, data TEXT NOT NULL)");
    }

    public List<DownloadItem> LoadDownloads() => Query("SELECT data FROM downloads")
        .Select(j => JsonSerializer.Deserialize<DownloadItem>(j)!).OrderByDescending(d => d.Added).ToList();

    public void Save(DownloadItem item) =>
        Execute("INSERT OR REPLACE INTO downloads VALUES(?,?)", item.Id.ToString(), JsonSerializer.Serialize(item));

    public void Delete(Guid id) => Execute("DELETE FROM downloads WHERE id=?", id.ToString());

    public AppSettings LoadSettings() =>
        Query("SELECT data FROM settings WHERE id='app'") is [var json]
            ? JsonSerializer.Deserialize<AppSettings>(json)! : new AppSettings();

    public void SaveSettings(AppSettings settings) =>
        Execute("INSERT OR REPLACE INTO settings VALUES('app',?)", JsonSerializer.Serialize(settings));

    private void Execute(string sql, params string[] args) => Query(sql, args);

    private List<string> Query(string sql, params string[] args)
    {
        lock (_gate)
        {
            Check(sqlite3_prepare_v2(_db, sql, -1, out var statement, 0));
            try
            {
                for (var i = 0; i < args.Length; i++)
                    Check(sqlite3_bind_text(statement, i + 1, args[i], -1, -1));   // -1 = copy the string
                var rows = new List<string>();
                int code;
                while ((code = sqlite3_step(statement)) == 100)
                    rows.Add(Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 0)) ?? "");
                if (code != 101) Check(code);
                return rows;
            }
            finally { sqlite3_finalize(statement); }
        }
    }

    private void Check(int code)
    {
        if (code != 0) throw new IOException($"SQLite error {code}: {Marshal.PtrToStringUTF8(sqlite3_errmsg(_db))}");
    }

    public void Dispose() => sqlite3_close_v2(_db);

    [DllImport(Lib)] private static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint db);
    [DllImport(Lib)] private static extern int sqlite3_close_v2(nint db);
    [DllImport(Lib)] private static extern nint sqlite3_errmsg(nint db);
    [DllImport(Lib)] private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out nint statement, nint tail);
    [DllImport(Lib)] private static extern int sqlite3_bind_text(nint statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int length, nint destructor);
    [DllImport(Lib)] private static extern int sqlite3_step(nint statement);
    [DllImport(Lib)] private static extern nint sqlite3_column_text(nint statement, int column);
    [DllImport(Lib)] private static extern int sqlite3_finalize(nint statement);
}
