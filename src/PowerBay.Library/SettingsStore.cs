using System.Globalization;

namespace PowerBay.Library;

/// <summary>Ajustes clave/valor (tabla settings) y estado de la cola para retomar donde se dejó.</summary>
public sealed class SettingsStore(LibraryDb db)
{
    public string? Get(string key)
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, "SELECT value FROM settings WHERE key=@k", ("@k", key));
        return cmd.ExecuteScalar() as string;
    }

    public void Set(string key, string value)
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, "INSERT INTO settings(key,value) VALUES(@k,@v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("@k", key), ("@v", value));
        cmd.ExecuteNonQuery();
    }

    public double GetDouble(string key, double dflt) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : dflt;
    public void SetDouble(string key, double v) => Set(key, v.ToString("R", CultureInfo.InvariantCulture));
    public bool GetBool(string key, bool dflt) => Get(key) is { } s ? s == "1" : dflt;
    public void SetBool(string key, bool v) => Set(key, v ? "1" : "0");

    // ---- cola persistente ----
    public void SaveQueue(SavedQueue q)
    {
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        using (var d = LibraryDb.Cmd(c, "DELETE FROM queue_items")) d.ExecuteNonQuery();
        var pos = 0;
        foreach (var id in q.TrackIds)
            using (var i = LibraryDb.Cmd(c, "INSERT INTO queue_items(position, track_id) VALUES(@p,@t)", ("@p", pos++), ("@t", id))) i.ExecuteNonQuery();
        using (var u = LibraryDb.Cmd(c, "UPDATE queue_state SET current_pos=@c, position_ms=@m, repeat_mode=@r, shuffle=@s WHERE id=1",
            ("@c", q.Current), ("@m", q.PositionMs), ("@r", q.Repeat), ("@s", q.Shuffle ? 1 : 0))) u.ExecuteNonQuery();
        tx.Commit();
    }

    public SavedQueue? LoadQueue()
    {
        using var c = db.Connect();
        var ids = new List<long>();
        using (var cmd = LibraryDb.Cmd(c, "SELECT track_id FROM queue_items ORDER BY position"))
        using (var r = cmd.ExecuteReader()) while (r.Read()) ids.Add(r.GetInt64(0));
        if (ids.Count == 0) return null;
        using var s = LibraryDb.Cmd(c, "SELECT current_pos, position_ms, repeat_mode, shuffle FROM queue_state WHERE id=1");
        using var rd = s.ExecuteReader();
        if (!rd.Read()) return null;
        return new SavedQueue(ids, rd.IsDBNull(0) ? 0 : rd.GetInt32(0), rd.GetInt64(1), rd.GetString(2), rd.GetInt32(3) == 1);
    }
}

/// <summary>Cola guardada: pistas en orden de reproducción.</summary>
public sealed record SavedQueue(IReadOnlyList<long> TrackIds, int Current, long PositionMs, string Repeat, bool Shuffle);
