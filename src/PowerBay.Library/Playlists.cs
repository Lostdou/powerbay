using Microsoft.Data.Sqlite;

namespace PowerBay.Library;

public sealed record PlaylistRow(long Id, string Name, int Count);
public sealed record BookmarkRow(long Id, long TrackId, long PositionMs, long CreatedAt);

/// <summary>Listas de reproducción (orden propio, una pista puede repetirse) y marcadores de posición por pista.</summary>
public sealed class PlaylistStore(LibraryDb db, LibraryRepo repo)
{
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public IReadOnlyList<PlaylistRow> List()
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, "SELECT p.id, p.name, COUNT(i.track_id) FROM playlists p LEFT JOIN playlist_items i ON i.playlist_id=p.id GROUP BY p.id ORDER BY p.name COLLATE NOCASE");
        using var r = cmd.ExecuteReader();
        var l = new List<PlaylistRow>();
        while (r.Read()) l.Add(new(r.GetInt64(0), r.GetString(1), r.GetInt32(2)));
        return l;
    }

    /// <summary>Crea la lista; si el nombre ya existe devuelve la existente.</summary>
    public long Create(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("nombre vacío", nameof(name));
        using var c = db.Connect();
        using (var q = LibraryDb.Cmd(c, "SELECT id FROM playlists WHERE name=@n COLLATE NOCASE", ("@n", name)))
            if (q.ExecuteScalar() is { } existing) return Convert.ToInt64(existing);
        using var cmd = LibraryDb.Cmd(c, "INSERT INTO playlists(name, created_at, updated_at) VALUES (@n, @t, @t); SELECT last_insert_rowid()", ("@n", name), ("@t", Now));
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public void Rename(long id, string name) => Run("UPDATE playlists SET name=@n, updated_at=@t WHERE id=@i", ("@n", name.Trim()), ("@t", Now), ("@i", id));
    public void Delete(long id) => Run("DELETE FROM playlists WHERE id=@i", ("@i", id));

    public IReadOnlyList<TrackRow> Tracks(long id)
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, "SELECT track_id FROM playlist_items WHERE playlist_id=@i ORDER BY position", ("@i", id));
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        var byId = repo.TracksByIds(ids.Distinct()).ToDictionary(t => t.Id);
        return ids.Where(byId.ContainsKey).Select(i => byId[i]).ToList();   // respeta orden y repeticiones
    }

    public void Add(long id, IEnumerable<long> trackIds)
    {
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        using (var m = LibraryDb.Cmd(c, "SELECT COALESCE(MAX(position)+1, 0) FROM playlist_items WHERE playlist_id=@i", ("@i", id))) { m.Transaction = tx; var pos = Convert.ToInt64(m.ExecuteScalar());
            foreach (var t in trackIds)
            {
                using var ins = LibraryDb.Cmd(c, "INSERT INTO playlist_items(playlist_id, position, track_id) VALUES (@p, @o, @t)", ("@p", id), ("@o", pos++), ("@t", t));
                ins.Transaction = tx; ins.ExecuteNonQuery();
            } }
        using (var u = LibraryDb.Cmd(c, "UPDATE playlists SET updated_at=@t WHERE id=@i", ("@t", Now), ("@i", id))) { u.Transaction = tx; u.ExecuteNonQuery(); }
        tx.Commit();
    }

    /// <summary>Quita el ítem en <paramref name="position"/> (índice 0..n-1 en el orden actual) y reindexa.</summary>
    public void RemoveAt(long id, int position) => Rewrite(id, l => { if (position >= 0 && position < l.Count) l.RemoveAt(position); });

    public void Move(long id, int from, int to) => Rewrite(id, l =>
    {
        if (from < 0 || from >= l.Count || to < 0 || to >= l.Count) return;
        var t = l[from]; l.RemoveAt(from); l.Insert(to, t);
    });

    private void Rewrite(long id, Action<List<long>> edit)
    {
        using var c = db.Connect();
        using var tx = c.BeginTransaction();
        var list = new List<long>();
        using (var q = LibraryDb.Cmd(c, "SELECT track_id FROM playlist_items WHERE playlist_id=@i ORDER BY position", ("@i", id))) { q.Transaction = tx; using var r = q.ExecuteReader(); while (r.Read()) list.Add(r.GetInt64(0)); }
        edit(list);
        using (var d = LibraryDb.Cmd(c, "DELETE FROM playlist_items WHERE playlist_id=@i", ("@i", id))) { d.Transaction = tx; d.ExecuteNonQuery(); }
        for (var p = 0; p < list.Count; p++)
        {
            using var ins = LibraryDb.Cmd(c, "INSERT INTO playlist_items(playlist_id, position, track_id) VALUES (@i, @p, @t)", ("@i", id), ("@p", p), ("@t", list[p]));
            ins.Transaction = tx; ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ---- marcadores ----
    public void AddBookmark(long trackId, long positionMs) =>
        Run("INSERT OR IGNORE INTO bookmarks(track_id, position_ms, created_at) VALUES (@t, @p, @c)", ("@t", trackId), ("@p", Math.Max(0, positionMs)), ("@c", Now));

    public IReadOnlyList<BookmarkRow> Bookmarks(long trackId)
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, "SELECT id, track_id, position_ms, created_at FROM bookmarks WHERE track_id=@t ORDER BY position_ms", ("@t", trackId));
        using var r = cmd.ExecuteReader();
        var l = new List<BookmarkRow>();
        while (r.Read()) l.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)));
        return l;
    }

    public void DeleteBookmark(long id) => Run("DELETE FROM bookmarks WHERE id=@i", ("@i", id));

    private void Run(string sql, params (string, object?)[] ps)
    {
        using var c = db.Connect();
        using var cmd = LibraryDb.Cmd(c, sql, ps);
        cmd.ExecuteNonQuery();
    }
}
