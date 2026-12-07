using PowerBay.Library;

namespace PowerBay.Library.Tests;

public sealed class TempLibrary : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "powerbay-test-" + Guid.NewGuid().ToString("N"));
    public string Music => Path.Combine(Dir, "Music");
    public LibraryDb Db { get; }
    public LibraryRepo Repo { get; }

    public TempLibrary()
    {
        Directory.CreateDirectory(Music);
        Db = LibraryDb.Open(Path.Combine(Dir, "lib.db"));
        Repo = new LibraryRepo(Db);
    }

    /// <summary>WAV PCM 16-bit mono de silencio con tags opcionales.</summary>
    public string MakeWav(string relPath, double seconds = 1, int rate = 8000, string? title = null, string? artist = null,
        string? album = null, string? albumArtist = null, uint track = 0, uint year = 0, string? genre = null)
    {
        var path = Path.Combine(Music, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var n = (int)(seconds * rate);
        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(n * 2); w.Write(new byte[n * 2]);
        }
        if (title != null || artist != null || album != null)
        {
            using var f = TagLib.File.Create(path);
            if (title != null) f.Tag.Title = title;
            if (artist != null) f.Tag.Performers = [artist];
            if (album != null) f.Tag.Album = album;
            if (albumArtist != null) f.Tag.AlbumArtists = [albumArtist];
            if (track > 0) f.Tag.Track = track;
            if (year > 0) f.Tag.Year = year;
            if (genre != null) f.Tag.Genres = [genre];
            f.Save();
        }
        return path;
    }

    public Task<ScanResult> Scan() => new Scanner(Db).ScanAsync(Music);

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch (IOException) { /* SQLite puede retener el archivo un instante */ }
    }
}
