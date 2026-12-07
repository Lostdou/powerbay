namespace PowerBay.Library;

public sealed record TrackRow(
    long Id, string Path, string Title, string? Artist, string? Album, string? AlbumArtist, string? Genre,
    int? Year, int? TrackNo, int? DiscNo, long DurationMs, string Codec, int SampleRate, int? BitDepth,
    int Channels, int? BitrateKbps, long CueStartMs, long? CueEndMs, int Rating, int PlayCount,
    long FolderId, long? AlbumId, double? RgTrackGainDb, double? RgTrackPeak, double? RgAlbumGainDb, double? RgAlbumPeak)
{
    /// <summary>Duración efectiva (respeta CUE).</summary>
    public long PlayDurationMs => CueEndMs.HasValue ? CueEndMs.Value - CueStartMs : DurationMs - CueStartMs;
}

public sealed record GroupRow(long Id, string Name, int Count, string? Extra = null);

public enum TrackSort { Default, Title, Artist, Album, Added, MostPlayed, TopRated, Year }

public sealed record TrackFilter(
    long? AlbumId = null, long? ArtistId = null, long? GenreId = null, long? ComposerId = null,
    long? FolderId = null, int? Year = null, TrackSort Sort = TrackSort.Default, int Limit = 0, bool OnlyPlayed = false, bool OnlyRated = false);

public sealed record ScanProgress(int Processed, int Total, string Current);
public sealed record ScanResult(int Added, int Updated, int Skipped, int Removed, int Failed, TimeSpan Elapsed);
