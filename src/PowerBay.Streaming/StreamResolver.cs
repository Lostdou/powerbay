using System.Collections.Concurrent;

namespace PowerBay.Streaming;

/// <summary>
/// De una pista de Spotify/Tidal (artista + título + duración) a un stream reproducible: busca con yt-dlp, elige con <see cref="StreamMatcher"/>
/// y resuelve la URL directa. Recuerda qué video corresponde a cada pista (no vuelve a buscar) y la URL hasta que está por caducar.
/// </summary>
public sealed class StreamResolver(YtDlp ytdlp)
{
    private readonly ConcurrentDictionary<string, string> _videoOf = new();            // clave de pista -> id del video elegido
    private readonly ConcurrentDictionary<string, ResolvedStream> _urls = new();
    private readonly ConcurrentDictionary<string, Task<ResolvedStream>> _inflight = new();
    private readonly SemaphoreSlim _gate = new(2);                                       // como mucho 2 yt-dlp a la vez

    /// <summary>Mapas pista -> video guardados por la app en otra sesión.</summary>
    public void Remember(string trackKey, string videoId) => _videoOf[trackKey] = videoId;
    public IReadOnlyDictionary<string, string> Matches => _videoOf;
    public event Action<string, string>? MatchFound;   // (trackKey, videoId): para persistir

    public bool TryGetCached(RemoteTrack t, out ResolvedStream stream)
    {
        if (_urls.TryGetValue(t.Key, out var s) && s.Fresh) { stream = s; return true; }
        stream = null!; return false;
    }

    public Task<ResolvedStream> ResolveAsync(RemoteTrack t, CancellationToken ct = default)
    {
        if (TryGetCached(t, out var hit)) return Task.FromResult(hit);
        return _inflight.GetOrAdd(t.Key, _ => Run(t, ct));   // dos pedidos de la misma pista comparten el trabajo
    }

    private async Task<ResolvedStream> Run(RemoteTrack t, CancellationToken ct)
    {
        try
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (t.Service == "yt") _videoOf[t.Key] = t.Id;   // ya es un video de YouTube: no hay nada que buscar
                if (!_videoOf.TryGetValue(t.Key, out var vid))
                {
                    vid = await FindVideo(t, ct) ?? throw new YtDlpException($"No encontré audio para «{t.Artist} – {t.Title}».");
                    _videoOf[t.Key] = vid;
                    MatchFound?.Invoke(t.Key, vid);
                }
                ResolvedStream s;
                try { s = await ytdlp.ResolveAsync(vid, ct); }
                catch (YtDlpException) when (_videoOf.TryRemove(t.Key, out _))
                {   // el video pudo borrarse: una búsqueda nueva antes de rendirse
                    vid = await FindVideo(t, ct) ?? throw new YtDlpException($"No encontré audio para «{t.Artist} – {t.Title}».");
                    _videoOf[t.Key] = vid; MatchFound?.Invoke(t.Key, vid);
                    s = await ytdlp.ResolveAsync(vid, ct);
                }
                _urls[t.Key] = s;
                return s;
            }
            finally { _gate.Release(); }
        }
        finally { _inflight.TryRemove(t.Key, out _); }
    }

    private async Task<string?> FindVideo(RemoteTrack t, CancellationToken ct)
    {
        // 1.º "artista título" (suele traer el canal "Artista - Topic"); 2.º con "topic" por si el primero no tiene versión oficial.
        foreach (var q in new[] { $"{t.PrimaryArtist} {t.Title}", $"{t.PrimaryArtist} {t.Title} topic" })
        {
            var found = await ytdlp.SearchAsync(q, 10, ct);
            if (StreamMatcher.Best(t, found) is { } best) return best.Id;
        }
        return null;
    }
}
