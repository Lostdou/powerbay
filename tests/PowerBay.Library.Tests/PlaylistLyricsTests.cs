using PowerBay.Library;

namespace PowerBay.Library.Tests;

public class PlaylistLyricsTests
{
    private static async Task<(TempLibrary L, PlaylistStore S, long[] Ids)> Setup()
    {
        var l = new TempLibrary();
        l.MakeWav("a.wav", title: "A", artist: "X"); l.MakeWav("b.wav", title: "B", artist: "X"); l.MakeWav("c.wav", title: "C", artist: "X");
        await l.Scan();
        var ids = l.Repo.Tracks(new TrackFilter(Sort: TrackSort.Title)).Select(t => t.Id).ToArray();
        return (l, new PlaylistStore(l.Db, l.Repo), ids);
    }

    [Fact]
    public async Task Playlist_crud_orden_y_repetidos()
    {
        var (l, s, ids) = await Setup(); using var _ = l;
        var p = s.Create("Mix");
        Assert.Equal(p, s.Create("mix"));   // mismo nombre (sin distinguir mayúsculas) = misma lista
        s.Add(p, [ids[2], ids[0], ids[0], ids[1]]);
        Assert.Equal(["C", "A", "A", "B"], s.Tracks(p).Select(t => t.Title));
        Assert.Equal(4, s.List().Single().Count);

        s.Move(p, 3, 0);
        Assert.Equal(["B", "C", "A", "A"], s.Tracks(p).Select(t => t.Title));
        s.RemoveAt(p, 2);
        Assert.Equal(["B", "C", "A"], s.Tracks(p).Select(t => t.Title));

        s.Rename(p, "Otro");
        Assert.Equal("Otro", s.List().Single().Name);
        s.Delete(p);
        Assert.Empty(s.List());
    }

    [Fact]
    public async Task Borrar_pista_la_quita_de_la_lista_y_marcadores_son_unicos()
    {
        var (l, s, ids) = await Setup(); using var _ = l;
        var p = s.Create("P"); s.Add(p, ids);
        s.AddBookmark(ids[0], 5000); s.AddBookmark(ids[0], 5000); s.AddBookmark(ids[0], 1000);
        Assert.Equal([1000L, 5000L], s.Bookmarks(ids[0]).Select(b => b.PositionMs));
        s.DeleteBookmark(s.Bookmarks(ids[0])[0].Id);
        Assert.Single(s.Bookmarks(ids[0]));

        using var c = l.Db.Connect();
        using var cmd = c.CreateCommand(); cmd.CommandText = $"DELETE FROM tracks WHERE id={ids[1]}"; cmd.ExecuteNonQuery();
        Assert.Equal(2, s.Tracks(p).Count);   // ON DELETE CASCADE
    }

    [Fact]
    public void Lrc_parsea_tiempos_multiples_y_offset()
    {
        const string lrc = "[ti:Song]\r\n[offset:500]\r\n[00:01.50]uno\n[00:03.00][00:10.25]dos\n[01:02]tres\nsin tiempo\n";
        var l = Lyrics.ParseLrc(lrc);
        Assert.Equal(4, l.Count);
        Assert.Equal(TimeSpan.FromSeconds(1.0), l[0].Time);        // 1.5 - 0.5
        Assert.Equal(["uno", "dos", "dos", "tres"], l.Select(x => x.Text));
        Assert.Equal(TimeSpan.FromSeconds(9.75), l[2].Time);
        Assert.Equal(TimeSpan.FromSeconds(61.5), l[3].Time);

        Assert.Equal(-1, Lyrics.IndexAt(l, TimeSpan.FromSeconds(0.5)));
        Assert.Equal(0, Lyrics.IndexAt(l, TimeSpan.FromSeconds(1.0)));
        Assert.Equal(1, Lyrics.IndexAt(l, TimeSpan.FromSeconds(5)));
        Assert.Equal(3, Lyrics.IndexAt(l, TimeSpan.FromMinutes(5)));
        Assert.Empty(Lyrics.ParseLrc("solo texto\nsin tiempos"));
    }

    [Fact]
    public async Task Letra_junto_al_archivo()
    {
        var (l, _, _) = await Setup(); using var _l = l;
        var wav = Path.Combine(l.Music, "a.wav");
        File.WriteAllText(Path.ChangeExtension(wav, ".lrc"), "[00:00.00]hola\n[00:02.00]mundo");
        var (synced, plain) = Lyrics.Load(wav);
        Assert.Null(plain); Assert.Equal(2, synced.Count);
        File.WriteAllText(Path.ChangeExtension(wav, ".lrc"), "letra plana");
        (synced, plain) = Lyrics.Load(wav);
        Assert.Empty(synced); Assert.Equal("letra plana", plain);
        Assert.Equal((0, (string?)null), (Lyrics.Load(Path.Combine(l.Music, "b.wav")).Synced.Count, Lyrics.Load(Path.Combine(l.Music, "b.wav")).Plain));
    }
}
