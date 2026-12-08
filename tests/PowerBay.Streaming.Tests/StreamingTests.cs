using PowerBay.Streaming;

namespace PowerBay.Streaming.Tests;

public class MatcherTests
{
    private static readonly RemoteTrack Song = new("spotify", "abc", "Bohemian Rhapsody - Remastered 2011", "Queen", "A Night at the Opera", 354_000, "GBUM71029604", null);

    [Fact]
    public void PrefersTopicChannelOverMusicVideo()
    {
        var c = new[]
        {
            new Candidate("vid", "Queen - Bohemian Rhapsody (Official Video Remastered)", "Queen Official", 359_000, ""),
            new Candidate("topic", "Bohemian Rhapsody - Remastered 2011", "Queen - Topic", 355_000, ""),
        };
        Assert.Equal("topic", StreamMatcher.Best(Song, c)?.Id);
    }

    [Fact]
    public void RejectsLiveCoverAndWrongDuration()
    {
        var c = new[]
        {
            new Candidate("live", "Queen - Bohemian Rhapsody (Live at Wembley)", "Queen Official", 356_000, ""),
            new Candidate("cover", "Bohemian Rhapsody - Queen cover", "Some Band", 354_000, ""),
            new Candidate("long", "Queen - Bohemian Rhapsody", "Queen - Topic", 600_000, ""),
            new Candidate("other", "Another Song", "Queen - Topic", 354_000, ""),
        };
        Assert.Null(StreamMatcher.Best(Song, c));
    }

    [Fact]
    public void KeepsLiveVersionWhenTheTrackItselfIsLive()
    {
        var live = new RemoteTrack("tidal", "1", "Bohemian Rhapsody (Live)", "Queen", null, 360_000, null, null);
        var c = new[] { new Candidate("l", "Queen - Bohemian Rhapsody (Live at Wembley)", "Queen Official", 362_000, "") };
        Assert.Equal("l", StreamMatcher.Best(live, c)?.Id);
    }

    [Fact]
    public void IgnoresAccentsAndPunctuation()
    {
        var t = new RemoteTrack("spotify", "x", "Corazón Espinado", "Santana", null, 270_000, null, null);
        var c = new[] { new Candidate("a", "Santana - Corazon Espinado (feat. Maná)", "Santana - Topic", 271_000, "") };
        Assert.Equal("a", StreamMatcher.Best(t, c)?.Id);
    }

    [Fact]
    public void WorksWithoutKnownDuration()
    {
        var t = Song with { DurationMs = 0 };
        var c = new[] { new Candidate("topic", "Bohemian Rhapsody", "Queen - Topic", 0, "") };
        Assert.Equal("topic", StreamMatcher.Best(t, c)?.Id);
    }
}

public class YtDlpParsingTests
{
    [Fact]
    public void ParsesFlatSearch()
    {
        const string json = """{"entries":[{"id":"abc","title":"T","channel":"Queen - Topic","duration":354.2,"url":"https://www.youtube.com/watch?v=abc"},{"title":"sin id"},{"id":"d","title":"U","uploader":"U1","duration":null}]}""";
        var r = YtDlp.ParseSearch(json);
        Assert.Equal(2, r.Count);
        Assert.Equal(354_200, r[0].DurationMs);
        Assert.Equal("U1", r[1].Channel);
        Assert.Equal("https://www.youtube.com/watch?v=d", r[1].Url);
    }

    [Fact]
    public void ParsesResolvedStreamAndExpiry()
    {
        const string json = """{"id":"abc","url":"https://rr1.googlevideo.com/videoplayback?expire=4102444800&x=1","acodec":"opus","abr":129.5,"http_headers":{"User-Agent":"UA/1","Accept":"*/*","Bad Name":"x","Evil":"a\r\nHost: x"}}""";
        var s = YtDlp.ParseResolved(json);
        Assert.Equal("opus", s.Codec);
        Assert.Equal(new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero), s.ExpiresAt);
        Assert.Contains("User-Agent: UA/1", s.Headers);
        Assert.DoesNotContain("Bad Name", s.Headers);
        Assert.DoesNotContain("Host: x", s.Headers);   // sin inyección de cabeceras
        Assert.True(s.Fresh);
    }

    [Fact]
    public void ParsesRequestedFormatsWhenNoTopLevelUrl()
    {
        const string json = """{"id":"z","requested_formats":[{"url":"https://h/a.webm","acodec":"opus"}]}""";
        Assert.Equal("https://h/a.webm", YtDlp.ParseResolved(json).Url);
    }

    [Fact]
    public void ExpiredUrlIsNotFresh() =>
        Assert.False(new ResolvedStream("u", "", DateTimeOffset.UtcNow.AddMinutes(1), null, null, "x").Fresh);
}

public class ResolverTests
{
    private sealed class Fake : IProcessRunner
    {
        public int Searches, Resolves;
        public Task<(int, string, string)> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
        {
            if (args.Any(a => a.StartsWith("ytsearch")))
            {
                Searches++;
                return Task.FromResult((0, """{"entries":[{"id":"top","title":"Bohemian Rhapsody","channel":"Queen - Topic","duration":355},{"id":"vid","title":"Bohemian Rhapsody (Live)","channel":"X","duration":355}]}""", ""));
            }
            Resolves++;
            return Task.FromResult((0, """{"id":"top","url":"https://h/v?expire=4102444800","acodec":"opus"}""", ""));
        }
    }

    private static readonly RemoteTrack T = new("spotify", "abc", "Bohemian Rhapsody", "Queen", null, 354_000, null, null);

    [Fact]
    public async Task SearchesOnceThenUsesTheCache()
    {
        var f = new Fake(); var r = new StreamResolver(new YtDlp("yt-dlp", f));
        string? found = null; r.MatchFound += (_, v) => found = v;
        var a = await r.ResolveAsync(T); var b = await r.ResolveAsync(T);
        Assert.Equal("top", found);
        Assert.Equal("https://h/v?expire=4102444800", a.Url);
        Assert.Equal(1, f.Searches); Assert.Equal(1, f.Resolves); Assert.Same(a, b);
    }

    [Fact]
    public async Task RememberedMatchSkipsTheSearch()
    {
        var f = new Fake(); var r = new StreamResolver(new YtDlp("yt-dlp", f));
        r.Remember(T.Key, "top");
        await r.ResolveAsync(T);
        Assert.Equal(0, f.Searches); Assert.Equal(1, f.Resolves);
    }

    [Fact]
    public async Task ConcurrentRequestsShareOneRun()
    {
        var f = new Fake(); var r = new StreamResolver(new YtDlp("yt-dlp", f));
        await Task.WhenAll(r.ResolveAsync(T), r.ResolveAsync(T), r.ResolveAsync(T));
        Assert.Equal(1, f.Resolves);
    }

    [Fact]
    public void StreamUriRoundTrip()
    {
        Assert.Equal(("spotify", "abc"), RemoteTrack.ParseUri(T.Uri));
        Assert.Null(RemoteTrack.ParseUri(@"C:\music\a.flac"));
        Assert.Null(RemoteTrack.ParseUri("pbstream://nada"));
    }
}
