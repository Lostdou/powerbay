using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PowerBay.Library;

/// <summary>Una entrada del catálogo AutoEq: un auricular con la corrección de una fuente de mediciones.</summary>
public sealed record AutoEqEntry(long Id, string Name, string Source, double PreampDb, string Bands)
{
    /// <summary>Texto para la lista de resultados.</summary>
    public string Title => $"{Name}  ·  {Source}";

    public EqPreset ToPreset() => new(0, Name, "autoeq", "parametric", PreampDb, ParseBands(Bands));

    /// <summary>"PK:105:0.7:6.3;LS:..." (tipo:Hz:Q:dB).</summary>
    internal static List<EqBandSpec> ParseBands(string s)
    {
        var res = new List<EqBandSpec>();
        foreach (var part in s.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = part.Split(':');
            if (f.Length != 4) continue;
            var type = f[0] switch { "LS" => "lowshelf", "HS" => "highshelf", _ => "peak" };
            double D(string x) => double.Parse(x, CultureInfo.InvariantCulture);
            res.Add(new EqBandSpec(type, D(f[1]), D(f[2]), D(f[3])));
            if (res.Count == AutoEq.MaxBands) break;
        }
        return res;
    }
}

/// <summary>Catálogo de solo lectura (data/autoeq/autoeq.db, ~10 300 auriculares). Si el archivo falta, la búsqueda devuelve vacío.</summary>
public sealed class AutoEqCatalog(string path)
{
    public bool Available => File.Exists(path);

    public int Count()
    {
        if (!Available) return 0;
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM autoeq";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Busca por todas las palabras (sin importar orden ni mayúsculas) en el nombre o la fuente.</summary>
    public IReadOnlyList<AutoEqEntry> Search(string query, int limit = 60)
    {
        var res = new List<AutoEqEntry>();
        if (!Available) return res;
        var words = query.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        var where = string.Join(" AND ", words.Select((_, i) => $"(name || ' ' || source) LIKE @w{i} ESCAPE '\\'"));
        cmd.CommandText = $"SELECT id, name, source, preamp, bands FROM autoeq {(words.Length > 0 ? "WHERE " + where : "")} ORDER BY name COLLATE NOCASE, source LIMIT @n";
        for (var i = 0; i < words.Length; i++)
            cmd.Parameters.AddWithValue($"@w{i}", "%" + words[i].Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
        cmd.Parameters.AddWithValue("@n", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read()) res.Add(new AutoEqEntry(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetDouble(3), r.GetString(4)));
        return res;
    }
}
