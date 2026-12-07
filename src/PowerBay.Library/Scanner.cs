using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace PowerBay.Library;

/// <summary>Escanea una carpeta raíz: tags con TagLibSharp en paralelo, escritura en un solo hilo, por lotes.</summary>
public sealed class Scanner(LibraryDb db)
{
    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".flac", ".ogg", ".oga", ".opus", ".m4a", ".aac", ".wav", ".wv", ".ape", ".wma", ".mpc" };

    private const int BatchSize = 500;
    private const int TagParallelism = 4;   // ponytail: fijo; subir si el escaneo de 10 000 pistas no llega a 60 s

    internal sealed record TagInfo(string Title, string? Artist, string? AlbumArtist, string? Album, string? Genre,
        string? Composer, int? Year, int? TrackNo, int? DiscNo, long DurationMs, int SampleRate, int? BitDepth,
        int Channels, int? BitrateKbps, double? RgTrackGain, double? RgTrackPeak, double? RgAlbumGain, double? RgAlbumPeak);

    private sealed record Existing(long Id, long MtimeMs, long Size);
    private sealed record Work(string Path, long MtimeMs, long Size, IReadOnlyList<CueTrack>? Cue, CueFile? CueFile);
    private sealed record Scanned(Work W, TagInfo? Tags);

    public async Task<ScanResult> ScanAsync(string rootPath, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var root = System.IO.Path.GetFullPath(rootPath).TrimEnd('\\', '/');
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);

        // 1) enumerar
        var audio = new List<string>();
        var cues = new List<string>();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, ReturnSpecialDirectories = false };
        foreach (var f in Directory.EnumerateFiles(root, "*", opts))
        {
            var ext = System.IO.Path.GetExtension(f);
            if (AudioExtensions.Contains(ext)) audio.Add(f);
            else if (ext.Equals(".cue", StringComparison.OrdinalIgnoreCase)) cues.Add(f);
        }
        ct.ThrowIfCancellationRequested();

        // 2) CUE: audio -> pistas
        var audioSet = new HashSet<string>(audio, StringComparer.OrdinalIgnoreCase);
        var cueMap = new Dictionary<string, CueFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var cuePath in cues)
        {
            try
            {
                foreach (var cf in CueParser.Parse(File.ReadAllText(cuePath)))
                {
                    var target = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(cuePath)!, cf.AudioFileName);
                    if (audioSet.Contains(target) && !cueMap.ContainsKey(target)) cueMap[target] = cf;
                }
            }
            catch (IOException) { }
        }

        // 3) estado existente + qué hay que leer
        using var conn = db.Connect();
        var rootId = EnsureRoot(conn, root);
        var existing = LoadExisting(conn, rootId);
        var seen = new HashSet<long>();
        var todo = new List<Work>();
        int skipped = 0;
        foreach (var path in audio)
        {
            FileInfo fi;
            try { fi = new FileInfo(path); } catch { continue; }
            var mt = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            cueMap.TryGetValue(path, out var cf);
            var rows = cf?.Tracks;
            bool unchanged;
            if (rows is { Count: > 0 })
                unchanged = rows.All(r => existing.TryGetValue((path, r.StartMs), out var e) && e.MtimeMs == mt && e.Size == fi.Length);
            else
                unchanged = existing.TryGetValue((path, 0), out var e0) && e0.MtimeMs == mt && e0.Size == fi.Length;
            if (unchanged)
            {
                skipped++;
                if (rows is { Count: > 0 }) foreach (var r in rows) seen.Add(existing[(path, r.StartMs)].Id);
                else seen.Add(existing[(path, 0)].Id);
            }
            else todo.Add(new Work(path, mt, fi.Length, rows, cf));
        }

        // 4) leer tags en paralelo -> escribir en un hilo
        var ch = Channel.CreateBounded<Scanned>(new BoundedChannelOptions(64) { SingleReader = true });
        var producer = Task.Run(async () =>
        {
            try
            {
                await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = TagParallelism, CancellationToken = ct },
                    async (w, token) => await ch.Writer.WriteAsync(new Scanned(w, ReadTags(w.Path)), token));
            }
            finally { ch.Writer.TryComplete(); }
        }, ct);

        int added = 0, updated = 0, failed = 0, processed = 0;
        var writer = new Writer(conn, rootId, root);
        await writer.BeginAsync();
        await foreach (var s in ch.Reader.ReadAllAsync(ct))
        {
            processed++;
            if (s.Tags is null) { failed++; }
            else
            {
                try
                {
                    foreach (var (id, isNew) in writer.Upsert(s.W, s.Tags))
                    {
                        seen.Add(id);
                        if (isNew) added++; else updated++;
                    }
                }
                catch (SqliteException) { failed++; }
            }
            if (processed % BatchSize == 0) await writer.CommitAndBeginAsync();
            if (processed % 25 == 0 || processed == todo.Count) progress?.Report(new ScanProgress(processed, todo.Count, s.W.Path));
        }
        await producer;
        await writer.CommitAsync();

        // 5) purgar lo que ya no está
        int removed = Purge(conn, rootId, seen);
        using (var t = conn.BeginTransaction())
        {
            Exec(conn, "UPDATE library_roots SET last_scan_at=@t WHERE id=@r", ("@t", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), ("@r", rootId));
            t.Commit();
        }
        return new ScanResult(added, updated, skipped, removed, failed, sw.Elapsed);
    }

    // ---------- tags ----------
    private static TagInfo? ReadTags(string path)
    {
        try
        {
            using var f = TagLib.File.Create(path);
            var t = f.Tag; var p = f.Properties;
            static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            static double? Rg(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : v;
            static int? N(uint v) => v == 0 ? null : (int)v;
            return new TagInfo(
                S(t.Title) ?? System.IO.Path.GetFileNameWithoutExtension(path),
                S(t.FirstPerformer), S(t.FirstAlbumArtist), S(t.Album), S(t.FirstGenre), S(t.FirstComposer),
                N(t.Year), N(t.Track), N(t.Disc),
                (long)p.Duration.TotalMilliseconds, p.AudioSampleRate, p.BitsPerSample > 0 ? p.BitsPerSample : null,
                Math.Max(1, p.AudioChannels), p.AudioBitrate > 0 ? p.AudioBitrate : null,
                Rg(t.ReplayGainTrackGain), Rg(t.ReplayGainTrackPeak), Rg(t.ReplayGainAlbumGain), Rg(t.ReplayGainAlbumPeak));
        }
        catch (Exception e) when (e is TagLib.CorruptFileException or TagLib.UnsupportedFormatException or IOException
                                      or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    // ---------- BD ----------
    private static long EnsureRoot(SqliteConnection c, string root)
    {
        Exec(c, "INSERT OR IGNORE INTO library_roots(path) VALUES(@p)", ("@p", root));
        return Convert.ToInt64(Scalar(c, "SELECT id FROM library_roots WHERE path=@p", ("@p", root)));
    }

    private static Dictionary<(string, long), Existing> LoadExisting(SqliteConnection c, long rootId)
    {
        var d = new Dictionary<(string, long), Existing>(new PathCueComparer());
        using var cmd = LibraryDb.Cmd(c, "SELECT t.path, t.cue_start_ms, t.id, t.mtime_ms, t.size_bytes FROM tracks t JOIN folders f ON f.id=t.folder_id WHERE f.root_id=@r", ("@r", rootId));
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[(r.GetString(0), r.GetInt64(1))] = new Existing(r.GetInt64(2), r.GetInt64(3), r.GetInt64(4));
        return d;
    }

    private sealed class PathCueComparer : IEqualityComparer<(string, long)>
    {
        public bool Equals((string, long) a, (string, long) b) => a.Item2 == b.Item2 && string.Equals(a.Item1, b.Item1, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string, long) k) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Item1), k.Item2);
    }

    private static int Purge(SqliteConnection c, long rootId, HashSet<long> seen)
    {
        var gone = new List<long>();
        using (var cmd = LibraryDb.Cmd(c, "SELECT t.id FROM tracks t JOIN folders f ON f.id=t.folder_id WHERE f.root_id=@r", ("@r", rootId)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) if (!seen.Contains(r.GetInt64(0))) gone.Add(r.GetInt64(0));
        using var tx = c.BeginTransaction();
        foreach (var id in gone)
        {
            Exec(c, "DELETE FROM tracks_fts WHERE rowid=@i", ("@i", id));
            Exec(c, "DELETE FROM tracks WHERE id=@i", ("@i", id));
        }
        Exec(c, "DELETE FROM albums WHERE id NOT IN (SELECT DISTINCT album_id FROM tracks WHERE album_id IS NOT NULL)");
        Exec(c, "DELETE FROM artists WHERE id NOT IN (SELECT artist_id FROM tracks WHERE artist_id IS NOT NULL UNION SELECT album_artist_id FROM albums WHERE album_artist_id IS NOT NULL)");
        Exec(c, "DELETE FROM genres WHERE id NOT IN (SELECT DISTINCT genre_id FROM tracks WHERE genre_id IS NOT NULL)");
        Exec(c, "DELETE FROM composers WHERE id NOT IN (SELECT DISTINCT composer_id FROM tracks WHERE composer_id IS NOT NULL)");
        tx.Commit();
        return gone.Count;
    }

    private static void Exec(SqliteConnection c, string sql, params (string, object?)[] ps) { using var cmd = LibraryDb.Cmd(c, sql, ps); cmd.ExecuteNonQuery(); }
    private static object? Scalar(SqliteConnection c, string sql, params (string, object?)[] ps) { using var cmd = LibraryDb.Cmd(c, sql, ps); return cmd.ExecuteScalar(); }

    /// <summary>Escritor con caches y comandos preparados; vive durante un escaneo.</summary>
    private sealed class Writer
    {
        private readonly SqliteConnection _c;
        private readonly long _rootId;
        private readonly string _root;
        private SqliteTransaction? _tx;
        private readonly Dictionary<string, long> _folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _artists = new(), _genres = new(), _composers = new();
        private readonly Dictionary<(string, long), long> _albums = new();
        private readonly SqliteCommand _upsert, _ftsDel, _ftsIns;

        public Writer(SqliteConnection c, long rootId, string root)
        {
            _c = c; _rootId = rootId; _root = root;
            _upsert = c.CreateCommand();
            _upsert.CommandText = """
                INSERT INTO tracks(path,folder_id,cue_start_ms,cue_end_ms,title,artist_id,album_id,genre_id,composer_id,track_no,disc_no,year,
                    duration_ms,codec,sample_rate,bit_depth,channels,bitrate_kbps,size_bytes,mtime_ms,
                    rg_track_gain_db,rg_track_peak,rg_album_gain_db,rg_album_peak,added_at)
                VALUES(@path,@folder,@cs,@ce,@title,@artist,@album,@genre,@composer,@tn,@dn,@year,
                    @dur,@codec,@sr,@bd,@ch,@br,@size,@mtime,@rgtg,@rgtp,@rgag,@rgap,@added)
                ON CONFLICT(path,cue_start_ms) DO UPDATE SET
                    folder_id=excluded.folder_id,cue_end_ms=excluded.cue_end_ms,title=excluded.title,artist_id=excluded.artist_id,
                    album_id=excluded.album_id,genre_id=excluded.genre_id,composer_id=excluded.composer_id,track_no=excluded.track_no,
                    disc_no=excluded.disc_no,year=excluded.year,duration_ms=excluded.duration_ms,codec=excluded.codec,
                    sample_rate=excluded.sample_rate,bit_depth=excluded.bit_depth,channels=excluded.channels,bitrate_kbps=excluded.bitrate_kbps,
                    size_bytes=excluded.size_bytes,mtime_ms=excluded.mtime_ms,rg_track_gain_db=excluded.rg_track_gain_db,
                    rg_track_peak=excluded.rg_track_peak,rg_album_gain_db=excluded.rg_album_gain_db,rg_album_peak=excluded.rg_album_peak
                RETURNING id, (added_at = @added) AS fresh
                """;
            _ftsDel = c.CreateCommand(); _ftsDel.CommandText = "DELETE FROM tracks_fts WHERE rowid=@id";
            _ftsIns = c.CreateCommand(); _ftsIns.CommandText = "INSERT INTO tracks_fts(rowid,title,artist,album) VALUES(@id,@t,@a,@al)";
        }

        public Task BeginAsync() { _tx = _c.BeginTransaction(); Bind(); return Task.CompletedTask; }
        public Task CommitAsync() { _tx?.Commit(); _tx = null; return Task.CompletedTask; }
        public async Task CommitAndBeginAsync() { await CommitAsync(); await BeginAsync(); }
        private void Bind() { _upsert.Transaction = _tx; _ftsDel.Transaction = _tx; _ftsIns.Transaction = _tx; }

        public IEnumerable<(long Id, bool IsNew)> Upsert(Work w, TagInfo t)
        {
            var dir = System.IO.Path.GetDirectoryName(w.Path)!;
            var folderId = EnsureFolder(dir);
            var codec = System.IO.Path.GetExtension(w.Path).TrimStart('.').ToLowerInvariant();

            if (w.Cue is { Count: > 0 } cue)
            {
                for (int i = 0; i < cue.Count; i++)
                {
                    var ct = cue[i];
                    long? end = i + 1 < cue.Count ? cue[i + 1].StartMs : null;
                    var tt = t with
                    {
                        Title = ct.Title ?? t.Title, Artist = ct.Performer ?? t.Artist,
                        Album = w.CueFile?.AlbumTitle ?? t.Album, TrackNo = ct.Number,
                        AlbumArtist = w.CueFile?.AlbumPerformer ?? t.AlbumArtist
                    };
                    yield return One(w, tt, folderId, codec, ct.StartMs, end);
                }
            }
            else yield return One(w, t, folderId, codec, 0, null);
        }

        private (long, bool) One(Work w, TagInfo t, long folderId, string codec, long cueStart, long? cueEnd)
        {
            long? artistId = t.Artist is null ? null : GetOrAddArtist(t.Artist);
            long? albumId = null;
            if (t.Album is not null)
            {
                var aaId = GetOrAddArtist(t.AlbumArtist ?? t.Artist ?? "Unknown Artist");
                albumId = GetOrAddAlbum(t.Album, aaId, t.Year);
            }
            long? genreId = t.Genre is null ? null : GetOrAddSimple("genres", _genres, t.Genre);
            long? composerId = t.Composer is null ? null : GetOrAddSimple("composers", _composers, t.Composer);

            var p = _upsert.Parameters; p.Clear();
            void P(string n, object? v) => p.AddWithValue(n, v ?? DBNull.Value);
            P("@path", w.Path); P("@folder", folderId); P("@cs", cueStart); P("@ce", cueEnd); P("@title", t.Title);
            P("@artist", artistId); P("@album", albumId); P("@genre", genreId); P("@composer", composerId);
            P("@tn", t.TrackNo); P("@dn", t.DiscNo); P("@year", t.Year);
            P("@dur", t.DurationMs); P("@codec", codec); P("@sr", t.SampleRate); P("@bd", t.BitDepth); P("@ch", t.Channels);
            P("@br", t.BitrateKbps); P("@size", w.Size); P("@mtime", w.MtimeMs);
            P("@rgtg", t.RgTrackGain); P("@rgtp", t.RgTrackPeak); P("@rgag", t.RgAlbumGain); P("@rgap", t.RgAlbumPeak);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            P("@added", now);
            long id; bool fresh;
            using (var r = _upsert.ExecuteReader()) { r.Read(); id = r.GetInt64(0); fresh = r.GetInt64(1) != 0; }

            _ftsDel.Parameters.Clear(); _ftsDel.Parameters.AddWithValue("@id", id); _ftsDel.ExecuteNonQuery();
            _ftsIns.Parameters.Clear();
            _ftsIns.Parameters.AddWithValue("@id", id);
            _ftsIns.Parameters.AddWithValue("@t", t.Title);
            _ftsIns.Parameters.AddWithValue("@a", t.Artist ?? "");
            _ftsIns.Parameters.AddWithValue("@al", t.Album ?? "");
            _ftsIns.ExecuteNonQuery();
            return (id, fresh);
        }

        private long EnsureFolder(string dir)
        {
            dir = dir.TrimEnd('\\', '/');
            if (_folders.TryGetValue(dir, out var id)) return id;
            long? parent = null;
            if (!string.Equals(dir, _root, StringComparison.OrdinalIgnoreCase))
            {
                var pd = System.IO.Path.GetDirectoryName(dir);
                if (pd != null && pd.Length >= _root.Length) parent = EnsureFolder(pd);
            }
            var name = System.IO.Path.GetFileName(dir);
            if (string.IsNullOrEmpty(name)) name = dir;
            Exec(_c, "INSERT OR IGNORE INTO folders(root_id,parent_id,path,name) VALUES(@r,@p,@path,@n)", _tx,
                ("@r", _rootId), ("@p", parent), ("@path", dir), ("@n", name));
            id = Convert.ToInt64(Scalar(_c, "SELECT id FROM folders WHERE path=@path", _tx, ("@path", dir)));
            return _folders[dir] = id;
        }

        private long GetOrAddArtist(string name)
        {
            if (_artists.TryGetValue(name, out var id)) return id;
            var sort = name.StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? name[4..] + ", The" : name;
            Exec(_c, "INSERT OR IGNORE INTO artists(name,sort_name) VALUES(@n,@s)", _tx, ("@n", name), ("@s", sort));
            id = Convert.ToInt64(Scalar(_c, "SELECT id FROM artists WHERE name=@n", _tx, ("@n", name)));
            return _artists[name] = id;
        }

        private long GetOrAddSimple(string table, Dictionary<string, long> cache, string name)
        {
            if (cache.TryGetValue(name, out var id)) return id;
            Exec(_c, $"INSERT OR IGNORE INTO {table}(name) VALUES(@n)", _tx, ("@n", name));   // tabla fija, no viene del usuario
            id = Convert.ToInt64(Scalar(_c, $"SELECT id FROM {table} WHERE name=@n", _tx, ("@n", name)));
            return cache[name] = id;
        }

        private long GetOrAddAlbum(string title, long albumArtistId, int? year)
        {
            if (_albums.TryGetValue((title, albumArtistId), out var id)) return id;
            Exec(_c, "INSERT OR IGNORE INTO albums(title,album_artist_id,year) VALUES(@t,@a,@y)", _tx, ("@t", title), ("@a", albumArtistId), ("@y", year));
            id = Convert.ToInt64(Scalar(_c, "SELECT id FROM albums WHERE title=@t AND album_artist_id=@a", _tx, ("@t", title), ("@a", albumArtistId)));
            return _albums[(title, albumArtistId)] = id;
        }

        private static void Exec(SqliteConnection c, string sql, SqliteTransaction? tx, params (string, object?)[] ps)
        { using var cmd = LibraryDb.Cmd(c, sql, ps); cmd.Transaction = tx; cmd.ExecuteNonQuery(); }
        private static object? Scalar(SqliteConnection c, string sql, SqliteTransaction? tx, params (string, object?)[] ps)
        { using var cmd = LibraryDb.Cmd(c, sql, ps); cmd.Transaction = tx; return cmd.ExecuteScalar(); }
    }
}
