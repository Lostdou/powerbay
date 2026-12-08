using System.Collections.Concurrent;
using PowerBay.Library;
using PowerBay.Playback;
using PowerBay.Streaming;

namespace PowerBay.App;

/// <summary>
/// Pistas "en línea" (YouTube hoy; Spotify/Tidal se suman como fuentes de <see cref="RemoteTrack"/>): las busca, las resuelve a una URL directa con yt-dlp
/// y se las da al reproductor, que las pasa por el mismo core y el mismo DSP que un archivo local. No se descarga nada.
/// </summary>
public sealed class OnlineService : IStreamSource
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ConcurrentDictionary<string, RemoteTrack> _known = new();   // clave "servicio:id" -> pista
    private readonly Func<string?> _ytdlpPath;
    private YtDlp? _yt;
    private StreamResolver? _resolver;

    public OnlineService(Func<string?> configuredYtDlpPath) => _ytdlpPath = configuredYtDlpPath;

    private YtDlp Tool => _yt ??= new YtDlp(YtDlp.Find(_ytdlpPath()) ?? throw new YtDlpException(
        Loc.T("No encontré yt-dlp. Ponelo en la carpeta «tools» junto a PowerBay.exe (o en el PATH) y volvé a intentar.")));
    public StreamResolver Resolver => _resolver ??= new StreamResolver(Tool);

    /// <summary>¿Hay yt-dlp para las búsquedas y reproducciones en línea?</summary>
    public bool Available => YtDlp.Find(_ytdlpPath()) is not null;

    // ---- IStreamSource ----
    public bool IsRemote(string path) => RemoteTrack.ParseUri(path) is not null;

    public bool TryGetReady(string path, out string url, out string? headers)
    {
        url = ""; headers = null;
        if (Lookup(path) is not { } t || _resolver is null || !_resolver.TryGetCached(t, out var s)) return false;
        url = s.Url; headers = s.Headers; return true;
    }

    public async Task EnsureAsync(string path) =>
        await Resolver.ResolveAsync(Lookup(path) ?? throw new YtDlpException(Loc.T("pista en línea desconocida")));

    private RemoteTrack? Lookup(string path) =>
        RemoteTrack.ParseUri(path) is var (svc, id) && _known.TryGetValue($"{svc}:{id}", out var t) ? t : null;

    // ---- búsqueda ----
    public async Task<IReadOnlyList<TrackRow>> SearchAsync(string query, CancellationToken ct = default)
    {
        var found = await Tool.SearchAsync(query, 15, ct);
        var rows = new List<TrackRow>();
        foreach (var c in found)
        {
            if (c.DurationMs <= 0) continue;   // directos y listas sin duración no sirven como pista
            var t = new RemoteTrack("yt", c.Id, c.Title, c.Channel.Replace(" - Topic", "", StringComparison.OrdinalIgnoreCase), null, c.DurationMs, null, $"https://i.ytimg.com/vi/{c.Id}/hqdefault.jpg");
            rows.Add(Register(t));
        }
        return rows;
    }

    /// <summary>Hace conocida una pista remota (para poder resolverla) y devuelve la fila que entra en la cola.</summary>
    public TrackRow Register(RemoteTrack t)
    {
        _known[t.Key] = t;
        return new TrackRow(0, t.Uri, t.Title, t.Artist, t.Album, null, null, null, null, null, t.DurationMs, "stream", 0, null, 2, null, 0, null, 0, 0, 0, 0, null, null, null, null);
    }

    /// <summary>Carátula de una pista remota, o null.</summary>
    public async Task<byte[]?> CoverAsync(string path)
    {
        if (Lookup(path)?.CoverUrl is not { } u) return null;
        try { return await Http.GetByteArrayAsync(u); } catch { return null; }
    }
}
