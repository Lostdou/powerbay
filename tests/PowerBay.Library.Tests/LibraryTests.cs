using PowerBay.Library;

namespace PowerBay.Library.Tests;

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
        if (Environment.GetEnvironmentVariable("POWERBAY_PERF") != "1") return;   // pesado: solo bajo demanda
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

public class EqPresetTests
{
    const string Sample = """
        Preamp: -6.2 dB
        Filter 1: ON LSC Fc 105 Hz Gain 8.1 dB Q 0.70
        Filter 2: ON PK Fc 2400 Hz Gain -3.4 dB Q 1.20
        Filter 3: OFF PK Fc 3000 Hz Gain 2.0 dB Q 2.00
        Filter 4: ON HSC Fc 10000 Hz Gain -2.6 dB Q 0.70
        Filter 5: ON LP Fc 18000 Hz
        Filter 6: ON PK Fc 5000 Hz Gain 1.5 dB
        """;

    [Fact]
    public void AutoEq_parses_preamp_and_filters()
    {
        var p = AutoEq.Parse("Test HP", Sample)!;
        Assert.Equal(-6.2, p.PreampDb); Assert.Equal("autoeq", p.Source); Assert.Equal("parametric", p.Kind);
        Assert.Equal(4, p.Bands.Count);                                   // OFF y LP se ignoran
        Assert.Equal(new EqBandSpec("lowshelf", 105, 0.70, 8.1), p.Bands[0]);
        Assert.Equal(new EqBandSpec("peak", 2400, 1.20, -3.4), p.Bands[1]);
        Assert.Equal("highshelf", p.Bands[2].Type);
        Assert.Equal(1.0, p.Bands[3].Q);                                  // sin Q: 1.0 en peak
        Assert.Null(AutoEq.Parse("x", "Preamp: -1 dB"));                  // sin filtros no es un preset
    }

    [Fact]
    public void Builtins_and_store_roundtrip()
    {
        Assert.Contains(EqBuiltins.All, p => p.Name == "Plano" && p.Bands.All(b => b.Gain == 0) && p.PreampDb == 0);
        var rock = EqBuiltins.All.Single(p => p.Name == "Rock");
        Assert.Equal(10, rock.Bands.Count); Assert.True(rock.PreampDb < 0);   // preamp compensa la subida
        using var t = new TempLibrary();
        var s = new EqPresetStore(t.Db);
        var id = s.Save(AutoEq.Parse("Mi auricular", Sample)!);
        s.Save(AutoEq.Parse("Mi auricular", Sample)!);                    // mismo nombre/origen: reemplaza
        var all = s.List();
        Assert.Single(all); Assert.Equal(4, all[0].Bands.Count); Assert.True(all[0].Id > 0 && id > 0);
        s.Delete(all[0].Id);
        Assert.Empty(s.List());
    }
}

public class AutoEqCatalogTests
{
    static string? Db()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "data", "autoeq", "autoeq.db"))) return Path.Combine(d.FullName, "data", "autoeq", "autoeq.db");
        return null;
    }

    [Fact]
    public void Catalog_searches_by_all_words_and_builds_presets()
    {
        var cat = new AutoEqCatalog(Db()!);
        Assert.True(cat.Count() > 10000);
        var hits = cat.Search("hd 600 sennheiser");                      // orden y mayúsculas no importan
        Assert.Contains(hits, e => e.Name == "Sennheiser HD 600");
        var p = hits.First(e => e.Name == "Sennheiser HD 600").ToPreset();
        Assert.Equal("autoeq", p.Source); Assert.Equal("parametric", p.Kind);
        Assert.InRange(p.Bands.Count, 5, AutoEq.MaxBands); Assert.InRange(p.PreampDb, -20, 0);
        Assert.All(p.Bands, b => { Assert.InRange(b.Freq, 10, 22000); Assert.InRange(b.Q, 0.05, 20); Assert.InRange(b.Gain, -20, 20); });
        Assert.Empty(cat.Search("zzzz-no-existe"));
        Assert.Empty(cat.Search("100%"));                                 // % no es comodín
        Assert.False(new AutoEqCatalog("no-existe.db").Available);
    }

    [Fact]
    public void Builtins_are_sane()
    {
        Assert.Equal("Plano", EqBuiltins.All[0].Name);
        Assert.True(EqBuiltins.All.Count >= 20);
        Assert.Equal(EqBuiltins.All.Count, EqBuiltins.All.Select(p => p.Name).Distinct().Count());
        foreach (var p in EqBuiltins.All)
        {
            Assert.InRange(p.PreampDb, -20, 0);
            Assert.NotEmpty(p.Bands);
            if (p.Kind == "graphic") Assert.Equal(10, p.Bands.Count);
        }
    }
}
