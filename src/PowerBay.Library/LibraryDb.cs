using System.Reflection;
using Microsoft.Data.Sqlite;

namespace PowerBay.Library;

/// <summary>Acceso a la BD SQLite de la biblioteca. Una conexión por operación (WAL permite lector + escritor).</summary>
public sealed class LibraryDb
{
    private readonly string _cs;
    public string Path { get; }

    private LibraryDb(string path)
    {
        Path = path;
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
    }

    public static LibraryDb Open(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var db = new LibraryDb(path);
        db.Migrate();
        return db;
    }

    public SqliteConnection Connect()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    private void Migrate()
    {
        using var c = Connect();
        using var v = c.CreateCommand();
        v.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(v.ExecuteScalar()) >= 1) return;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("schema.sql")
                      ?? throw new InvalidOperationException("schema.sql no está embebido");
        using var cmd = c.CreateCommand();
        cmd.CommandText = new StreamReader(s).ReadToEnd();
        cmd.ExecuteNonQuery();
    }

    // ---- helpers ----
    internal static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }
}
