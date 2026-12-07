using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerBay.Library;

/// <summary>Banda de un preset. Type: "peak" | "lowshelf" | "highshelf".</summary>
public sealed record EqBandSpec(string Type, double Freq, double Q, double Gain);

/// <summary>Preset de ecualizador (formato propio, ver docs/architecture.md). Kind: "graphic" | "parametric".</summary>
public sealed record EqPreset(long Id, string Name, string Source, string Kind, double PreampDb, IReadOnlyList<EqBandSpec> Bands);

public static class EqBuiltins
{
    public static readonly double[] GraphicFreqs = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    public const double GraphicQ = 1.41;   // ~1 octava entre bandas

    public static EqPreset Graphic(string name, params double[] gains)
    {
        var bands = GraphicFreqs.Select((f, i) => new EqBandSpec("peak", f, GraphicQ, i < gains.Length ? gains[i] : 0)).ToList();
        // Preamp negativo igual a la mayor subida: así el preset no recorta por sí solo.
        return new EqPreset(0, name, "builtin", "graphic", -Math.Max(0, gains.DefaultIfEmpty(0).Max()), bands);
    }

    public static IReadOnlyList<EqPreset> All { get; } =
    [
        Graphic("Plano", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        Graphic("Más graves", 6, 5, 4, 2, 0, 0, 0, 0, 0, 0),
        Graphic("Menos graves", -6, -5, -4, -2, 0, 0, 0, 0, 0, 0),
        Graphic("Más agudos", 0, 0, 0, 0, 0, 1, 3, 5, 6, 6),
        Graphic("Voces", -2, -2, -1, 1, 3, 4, 3, 1, 0, -1),
        Graphic("Rock", 5, 4, 2, -1, -2, -1, 2, 4, 5, 5),
        Graphic("Pop", -1, 2, 4, 5, 3, 0, -1, -1, -1, -1),
        Graphic("Jazz", 3, 2, 1, 2, -2, -2, 0, 1, 2, 3),
        Graphic("Clásica", 4, 3, 2, 1, -1, -1, 0, 2, 3, 4),
        Graphic("Electrónica", 5, 4, 1, 0, -2, 2, 1, 1, 4, 5),
    ];
}

/// <summary>Importa los presets paramétricos de AutoEq (ParametricEQ.txt, formato Equalizer APO).</summary>
public static partial class AutoEq
{
    [GeneratedRegex(@"^\s*Preamp:\s*(-?\d+(?:\.\d+)?)\s*dB", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex PreampRx();

    [GeneratedRegex(@"^\s*Filter\s*\d*:\s*(ON|OFF)\s+(\w+)\s+Fc\s+(\d+(?:\.\d+)?)\s*Hz(?:\s+Gain\s+(-?\d+(?:\.\d+)?)\s*dB)?(?:\s+Q\s+(\d+(?:\.\d+)?))?",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex FilterRx();

    public const int MaxBands = 32;

    /// <summary>Devuelve null si no hay ningún filtro reconocible. Filtros OFF o de otros tipos (LP/HP/…) se ignoran.</summary>
    public static EqPreset? Parse(string name, string text)
    {
        var pre = PreampRx().Match(text) is { Success: true } m ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        var bands = new List<EqBandSpec>();
        foreach (Match f in FilterRx().Matches(text))
        {
            if (!f.Groups[1].Value.Equals("ON", StringComparison.OrdinalIgnoreCase)) continue;
            var type = f.Groups[2].Value.ToUpperInvariant() switch
            {
                "PK" or "PEQ" => "peak",
                "LS" or "LSC" or "LSQ" => "lowshelf",
                "HS" or "HSC" or "HSQ" => "highshelf",
                _ => null,
            };
            if (type is null) continue;
            double D(Group g, double d) => g.Success ? double.Parse(g.Value, System.Globalization.CultureInfo.InvariantCulture) : d;
            bands.Add(new EqBandSpec(type, D(f.Groups[3], 1000), D(f.Groups[5], type == "peak" ? 1.0 : 0.707), D(f.Groups[4], 0)));
            if (bands.Count == MaxBands) break;
        }
        return bands.Count == 0 ? null : new EqPreset(0, name, "autoeq", "parametric", pre, bands);
    }
}

/// <summary>Presets de EQ guardados por el usuario / importados (tabla eq_presets). Los "builtin" viven en código.</summary>
public sealed class EqPresetStore(LibraryDb db)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public IReadOnlyList<EqPreset> List()
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, "SELECT id, name, source, kind, preamp_db, bands FROM eq_presets ORDER BY name COLLATE NOCASE");
        using var r = cmd.ExecuteReader();
        var res = new List<EqPreset>();
        while (r.Read())
            res.Add(new EqPreset(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDouble(4),
                JsonSerializer.Deserialize<List<EqBandSpec>>(r.GetString(5), Json) ?? []));
        return res;
    }

    /// <summary>Inserta o, si ya hay uno con el mismo nombre y origen, lo reemplaza. Devuelve el id.</summary>
    public long Save(EqPreset p)
    {
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        using (var del = LibraryDb.Cmd(c, "DELETE FROM eq_presets WHERE name=@n AND source=@s", ("@n", p.Name), ("@s", p.Source))) del.ExecuteNonQuery();
        using var ins = LibraryDb.Cmd(c, "INSERT INTO eq_presets(name, source, kind, preamp_db, bands) VALUES(@n,@s,@k,@p,@b); SELECT last_insert_rowid();",
            ("@n", p.Name), ("@s", p.Source), ("@k", p.Kind), ("@p", p.PreampDb), ("@b", JsonSerializer.Serialize(p.Bands, Json)));
        var id = Convert.ToInt64(ins.ExecuteScalar());
        tx.Commit();
        return id;
    }

    public void Delete(long id)
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, "DELETE FROM eq_presets WHERE id=@i", ("@i", id));
        cmd.ExecuteNonQuery();
    }
}
