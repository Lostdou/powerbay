using Vibra.Library;

namespace Vibra.Library.Tests;

public class CueParserTests
{
    [Fact]
    public void ParsesTracksAndTimes()
    {
        const string cue = """
            PERFORMER "Band"
            TITLE "Album X"
            FILE "disc.flac" WAVE
              TRACK 01 AUDIO
                TITLE "Uno"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Dos"
                PERFORMER "Guest"
                INDEX 00 04:58:00
                INDEX 01 05:00:37
            """;
        var f = Assert.Single(CueParser.Parse(cue));
        Assert.Equal("disc.flac", f.AudioFileName);
        Assert.Equal("Album X", f.AlbumTitle);
        Assert.Equal(2, f.Tracks.Count);
        Assert.Equal(0, f.Tracks[0].StartMs);
        Assert.Equal("Band", f.Tracks[0].Performer);
        Assert.Equal("Guest", f.Tracks[1].Performer);
        Assert.Equal(300_000 + 37 * 1000 / 75, f.Tracks[1].StartMs);   // 75 frames/s
    }
}

public class ScannerTests
{
    [Fact]
    public async Task ScansTagsAlbumsAndArtists()
    {
        using var lib = new TempLibrary();
        lib.MakeWav("A/1.wav", title: "Heráldica", artist: "Saramalacara", album: "Alb", track: 2, year: 2020, genre: "Rap");
        lib.MakeWav("A/2.wav", title: "Dos", artist: "Saramalacara", album: "Alb", track: 1, year: 2020);
        lib.MakeWav("B/3.wav");   // sin tags: usa el nombre de archivo

        var r = await lib.Scan();
        Assert.Equal(3, r.Added);
        Assert.Equal(0, r.Failed);

        var all = lib.Repo.Tracks();
        Assert.Equal(3, all.Count);
        Assert.Contains(all, t => t.Title == "3");
        var alb = Assert.Single(lib.Repo.Albums());
        Assert.Equal(2, alb.Count);
        var tracks = lib.Repo.Tracks(new TrackFilter(AlbumId: alb.Id));
        Assert.Equal(["Dos", "Heráldica"], tracks.Select(t => t.Title));   // orden por nº de pista
        Assert.Equal("Rap", tracks[1].Genre);
        Assert.Equal(2020, tracks[1].Year);
        Assert.Equal(2, lib.Repo.FoldersFlat().Count);
        Assert.Single(lib.Repo.Years());
    }

    [Fact]
    public async Task RescanSkipsUnchangedAndDetectsChangesAndRemovals()
    {
        using var lib = new TempLibrary();
        lib.MakeWav("a.wav", title: "A", artist: "X", album: "Alb");
        var b = lib.MakeWav("b.wav", title: "B", artist: "Y", album: "Otro");

        await lib.Scan();
        var r2 = await lib.Scan();
        Assert.Equal((0, 0, 2, 0), (r2.Added, r2.Updated, r2.Skipped, r2.Removed));

        // cambiar tags de b
        await Task.Delay(1100);
        using (var f = TagLib.File.Create(b)) { f.Tag.Title = "B2"; f.Save(); }
        var r3 = await lib.Scan();
        Assert.Equal(1, r3.Updated);
        Assert.Contains(lib.Repo.Tracks(), t => t.Title == "B2");

        // borrar b: se purga la pista y el álbum huérfano
        File.Delete(b);
        var r4 = await lib.Scan();
        Assert.Equal(1, r4.Removed);
        Assert.Single(lib.Repo.Tracks());
        Assert.Single(lib.Repo.Albums());
    }

    [Fact]
    public async Task CuePlusImageProducesOneRowPerTrack()
    {
        using var lib = new TempLibrary();
        lib.MakeWav("cd/disc.wav", seconds: 10);
        File.WriteAllText(Path.Combine(lib.Music, "cd/disc.cue"), """
            PERFORMER "P"
            TITLE "CD"
            FILE "disc.wav" WAVE
              TRACK 01 AUDIO
                TITLE "T1"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "T2"
                INDEX 01 00:04:00
            """);
        var r = await lib.Scan();
        Assert.Equal(2, r.Added);
        var t = lib.Repo.Tracks(new TrackFilter(Sort: TrackSort.Album));
        Assert.Equal(["T1", "T2"], t.Select(x => x.Title));
        Assert.Equal(4000, t[0].CueEndMs);
        Assert.Equal(4000, t[1].CueStartMs);
        Assert.Null(t[1].CueEndMs);
        Assert.InRange(t[1].PlayDurationMs, 5900, 6100);
        Assert.Equal("P", t[0].Artist);
    }

    [Fact]
    public async Task SearchIsPrefixAndDiacriticInsensitive()
    {
        using var lib = new TempLibrary();
        lib.MakeWav("1.wav", title: "Heráldica", artist: "Saramalacara", album: "A");
        lib.MakeWav("2.wav", title: "Otra", artist: "Alguien", album: "B");
        await lib.Scan();
        Assert.Single(lib.Repo.Search("heral"));
        Assert.Single(lib.Repo.Search("sarama"));
        Assert.Empty(lib.Repo.Search("zzz"));
        Assert.Empty(lib.Repo.Search("\"")); // entrada hostil: no revienta FTS5
        Assert.Equal(2, lib.Repo.Search("a").Count);
    }

    [Fact]
    public async Task PlayCountAndRatingFeedMostPlayedAndTopRated()
    {
        using var lib = new TempLibrary();
        lib.MakeWav("1.wav", title: "A"); lib.MakeWav("2.wav", title: "B");
        await lib.Scan();
        var ids = lib.Repo.Tracks().Select(t => t.Id).ToList();
        lib.Repo.RecordPlay(ids[1]); lib.Repo.RecordPlay(ids[1]);
        lib.Repo.SetRating(ids[0], 5);
        Assert.Equal("B", lib.Repo.Tracks(new TrackFilter(Sort: TrackSort.MostPlayed, OnlyPlayed: true)).Single().Title);
        Assert.Equal("A", lib.Repo.Tracks(new TrackFilter(Sort: TrackSort.TopRated, OnlyRated: true)).Single().Title);
        await lib.Scan();   // un re-escaneo no pierde contadores
        Assert.Equal(2, lib.Repo.Track(ids[1])!.PlayCount);
    }

    [Fact]
    public async Task PerfScan10kUnder60s()
    {
        if (Environment.GetEnvironmentVariable("VIBRA_PERF") != "1") return;   // pesado: solo bajo demanda
        using var lib = new TempLibrary();
        for (int i = 0; i < 10_000; i++)
            lib.MakeWav($"d{i % 100}/{i}.wav", seconds: 0.1, title: $"T{i}", artist: $"A{i % 300}", album: $"Al{i % 800}");
        var r = await lib.Scan();
        Console.WriteLine($"10k scan: {r.Elapsed.TotalSeconds:F1}s");
        Assert.Equal(10_000, r.Added);
        Assert.True(r.Elapsed.TotalSeconds < 60, $"escaneo tardó {r.Elapsed.TotalSeconds:F1}s");
    }
}

public class SettingsTests
{
    [Fact]
    public void Settings_and_queue_roundtrip()
    {
        using var t = new TempLibrary();
        var s = new SettingsStore(t.Db);
        Assert.Null(s.Get("volume"));
        Assert.Equal(0.8, s.GetDouble("volume", 0.8));
        s.SetDouble("volume", 0.35); s.SetBool("shuffle", true); s.Set("volume", "0.5");
        Assert.Equal(0.5, s.GetDouble("volume", 0));
        Assert.True(s.GetBool("shuffle", false));

        Assert.Null(s.LoadQueue());
        t.MakeWav("a.wav", title: "A"); t.MakeWav("b.wav", title: "B");
        new Scanner(t.Db).ScanAsync(t.Music).GetAwaiter().GetResult();
        var ids = t.Repo.Tracks().Select(x => x.Id).Reverse().ToList();
        s.SaveQueue(new SavedQueue(ids, 1, 4321, "all", true));
        s.SaveQueue(new SavedQueue(ids, 1, 4321, "all", true));   // guardar dos veces no duplica
        var q = s.LoadQueue()!;
        Assert.Equal(ids, q.TrackIds); Assert.Equal(1, q.Current); Assert.Equal(4321, q.PositionMs);
        Assert.Equal("all", q.Repeat); Assert.True(q.Shuffle);
    }
}
