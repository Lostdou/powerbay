using System.Text.Json;

namespace PowerBay.Streaming;

/// <summary>Una lista de un servicio (playlist o "me gusta"). <see cref="Id"/> = "liked" para las canciones guardadas.</summary>
public sealed record RemoteList(string Id, string Name, int Count);

/// <summary>Lo que la app necesita de Spotify o Tidal: solo metadatos (el audio sale de <see cref="StreamResolver"/>).</summary>
public interface IMusicService
{
    string Name { get; }
    string Id { get; }
    bool SignedIn { get; }
    Task<IReadOnlyList<RemoteTrack>> SearchAsync(string query, CancellationToken ct = default);
    Task<IReadOnlyList<RemoteList>> ListsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RemoteTrack>> ListTracksAsync(string listId, CancellationToken ct = default);
}

/// <summary>
/// Spotify Web API (solo metadatos). Credenciales del desarrollador (client id + secret): se validan con client_credentials y la sesión
/// del usuario se obtiene con Authorization Code (el secret va en la cabecera Basic). Redirect: <see cref="RedirectUri"/>.
/// </summary>
public sealed class SpotifyApi(HttpClient http) : IMusicService
{
    public const int Port = 53682;
    public static string RedirectUri => $"http://127.0.0.1:{Port}/callback";
    private const string Scopes = "playlist-read-private playlist-read-collaborative user-library-read";
    private const string AccountsAuthorize = "https://accounts.spotify.com/authorize", TokenUrl = "https://accounts.spotify.com/api/token", Api = "https://api.spotify.com/v1";

    private string _id = "", _secret = "";
    private OAuthTokens? _tok;
    private readonly SemaphoreSlim _refreshLock = new(1);
    // Spotify rechazó la sesión: hasta volver a conectar, cada pedido lo dice así y no con un "no está conectado" que confunde
    private bool _expired;
    private const string Expired = "La sesión de Spotify venció; volvé a conectar.";
    private string NotConnected => _expired ? Expired : "Spotify no está conectado.";

    public string Name => "Spotify";
    string IMusicService.Id => "spotify";
    public bool SignedIn => _tok?.Refresh is not null;
    /// <summary>Se dispara cuando hay un refresh token nuevo para guardar (null = sesión cerrada).</summary>
    public event Action<string?>? RefreshTokenChanged;
    /// <summary>Se dispara cuando Spotify rechaza el refresh token: la sesión venció o la revocaron y hay que volver a conectar.</summary>
    public event Action? SessionExpired;

    public void Configure(string clientId, string clientSecret, string? refreshToken)
    {
        _id = clientId.Trim(); _secret = clientSecret.Trim(); _expired = false;
        _tok = refreshToken is null ? null : new OAuthTokens("", DateTimeOffset.MinValue, refreshToken);
    }

    public void SignOut() { _tok = null; _id = _secret = ""; RefreshTokenChanged?.Invoke(null); }   // _expired sigue: si la sesión venció, lo que se pida después lo dice

    /// <summary>¿Son válidos el client id y el secret? Pide un token de aplicación (sin usuario).</summary>
    public async Task ValidateCredentialsAsync(CancellationToken ct = default)
    {
        if (_id.Length == 0 || _secret.Length == 0) throw new ServiceException("Falta el Client ID o el Client Secret.");
        try { await OAuth.TokenAsync(http, TokenUrl, [new("grant_type", "client_credentials")], $"{_id}:{_secret}", null, ct); }
        catch (ServiceException ex) { throw new ServiceException("Spotify rechazó las credenciales: " + ex.Message); }
    }

    /// <summary>Abre el navegador (<paramref name="openBrowser"/>) para que el usuario autorice y espera el redirect.</summary>
    public async Task SignInAsync(Action<string> openBrowser, CancellationToken ct = default)
    {
        var state = OAuth.RandomUrlSafe(16);
        var url = $"{AccountsAuthorize}?response_type=code&client_id={Uri.EscapeDataString(_id)}&redirect_uri={Uri.EscapeDataString(RedirectUri)}&scope={Uri.EscapeDataString(Scopes)}&state={state}";
        var waiting = OAuth.WaitForCodeAsync(Port, state, ct);   // escucha antes de abrir el navegador
        openBrowser(url);
        var code = await waiting;
        _tok = await OAuth.TokenAsync(http, TokenUrl, [new("grant_type", "authorization_code"), new("code", code), new("redirect_uri", RedirectUri)], $"{_id}:{_secret}", null, ct);
        RefreshTokenChanged?.Invoke(_tok.Refresh);
    }

    private async Task<string> AccessAsync(CancellationToken ct)
    {
        if (_tok is null) throw new ServiceException(NotConnected);
        if (_tok.Fresh) return _tok.Access;
        await _refreshLock.WaitAsync(ct);
        try
        {
            // mientras esperaba, otro pedido pudo encontrar la sesión vencida y cerrarla: mismo aviso, no un NullReferenceException
            if (_tok is null) throw new ServiceException(NotConnected);
            if (_tok.Fresh) return _tok.Access;
            try { _tok = await OAuth.TokenAsync(http, TokenUrl, [new("grant_type", "refresh_token"), new("refresh_token", _tok.Refresh!)], $"{_id}:{_secret}", _tok.Refresh, ct); }
            // solo un rechazo cierra la sesión: con Spotify caído o pidiendo bajar el ritmo el token sigue valiendo (sin red ni siquiera llega acá)
            catch (ServiceException ex) when (!ex.Transient) { _tok = null; _expired = true; RefreshTokenChanged?.Invoke(null); SessionExpired?.Invoke(); throw new ServiceException(Expired + " (" + ex.Message + ")"); }
            catch (ServiceException ex) { throw new ServiceException("Spotify: " + ex.Message, ex.Status); }
            RefreshTokenChanged?.Invoke(_tok.Refresh);
            return _tok.Access;
        }
        finally { _refreshLock.Release(); }
    }

    private async Task<JsonDocument> GetAsync(string pathOrUrl, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, pathOrUrl.StartsWith("http") ? pathOrUrl : Api + pathOrUrl);
            req.Headers.Authorization = new("Bearer", await AccessAsync(ct));
            using var res = await http.SendAsync(req, ct);
            // con varias páginas a la vez Spotify puede frenar (429): se espera lo que pide, hasta 10 s, y se reintenta
            if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(res.Headers.RetryAfter?.Delta?.TotalSeconds ?? 1, 10)), ct);
                continue;
            }
            var json = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode == System.Net.HttpStatusCode.Forbidden && pathOrUrl.Contains("/items"))
                throw new ServiceException("Spotify solo deja leer las listas que son tuyas o colaborativas.");
            if (!res.IsSuccessStatusCode) throw new ServiceException("Spotify: " + OAuth.ErrorText(json, (int)res.StatusCode), (int)res.StatusCode);
            return JsonDocument.Parse(json);
        }
    }

    /// <summary>Nombre del usuario conectado (valida de paso la sesión).</summary>
    public async Task<string> MeAsync(CancellationToken ct = default)
    {
        using var d = await GetAsync("/me", ct);
        var r = d.RootElement;
        return Str(r, "display_name") ?? Str(r, "id") ?? "usuario de Spotify";
    }

    // Modo desarrollo: la búsqueda admite como mucho 10 resultados por pedido.
    public async Task<IReadOnlyList<RemoteTrack>> SearchAsync(string query, CancellationToken ct = default)
    {
        var res = new List<RemoteTrack>();
        for (var off = 0; off < 20; off += 10)
        {
            using var d = await GetAsync($"/search?type=track&limit=10&offset={off}&q={Uri.EscapeDataString(query)}", ct);
            if (!d.RootElement.TryGetProperty("tracks", out var t) || !t.TryGetProperty("items", out var items)) break;
            var n = 0;
            foreach (var e in items.EnumerateArray()) { n++; if (ParseTrack(e) is { } rt) res.Add(rt); }
            if (n < 10) break;
        }
        return res;
    }

    public async Task<IReadOnlyList<RemoteList>> ListsAsync(CancellationToken ct = default)
    {
        var liked = 0;
        try { using var l = await GetAsync("/me/tracks?limit=1", ct); liked = l.RootElement.TryGetProperty("total", out var tt) ? tt.GetInt32() : 0; }
        catch (ServiceException) { /* sin el total igual se puede abrir */ }
        var res = new List<RemoteList> { new("liked", "Canciones que me gustan", liked) };
        var next = "/me/playlists?limit=50";
        while (next is not null && res.Count < 400)
        {
            using var d = await GetAsync(next, ct);
            foreach (var p in d.RootElement.GetProperty("items").EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object || Str(p, "id") is not { } id) continue;
                var count = p.TryGetProperty("tracks", out var t) && t.ValueKind == JsonValueKind.Object && t.TryGetProperty("total", out var n) ? n.GetInt32()
                          : p.TryGetProperty("items", out var t2) && t2.ValueKind == JsonValueKind.Object && t2.TryGetProperty("total", out var n2) ? n2.GetInt32() : 0;
                res.Add(new RemoteList(id, Str(p, "name") ?? "(sin nombre)", count));
            }
            next = d.RootElement.TryGetProperty("next", out var nx) && nx.ValueKind == JsonValueKind.String ? nx.GetString() : null;
        }
        return res;
    }

    // Hasta 1000 pistas por lista, en páginas de 50 pedidas de a 4 a la vez. Una por una, las 823 "me gusta" de una cuenta real
    // tardaban ~13 s (~750 ms por página) y la lista parecía no cargar nunca; de a 4 bajan a unos pocos segundos.
    private const int PageSize = 50, MaxListTracks = 1000, PagesAtOnce = 4;

    public async Task<IReadOnlyList<RemoteTrack>> ListTracksAsync(string listId, CancellationToken ct = default)
    {
        string Page(int offset) => listId == "liked" ? $"/me/tracks?limit={PageSize}&offset={offset}"
            : $"/playlists/{Uri.EscapeDataString(listId)}/items?limit={PageSize}&offset={offset}&additional_types=track";
        using var first = await GetAsync(Page(0), ct);
        // el total de la primera página dice cuántas faltan; cada una va a su casillero para conservar el orden de la lista
        var total = first.RootElement.TryGetProperty("total", out var tt) && tt.ValueKind == JsonValueKind.Number ? Math.Min(tt.GetInt32(), MaxListTracks) : 0;
        var pages = new List<RemoteTrack>[Math.Max(1, (total + PageSize - 1) / PageSize)];
        pages[0] = PageTracks(first.RootElement);
        await Parallel.ForEachAsync(Enumerable.Range(1, pages.Length - 1), new ParallelOptions { MaxDegreeOfParallelism = PagesAtOnce, CancellationToken = ct },
            async (i, c) => { using var d = await GetAsync(Page(i * PageSize), c); pages[i] = PageTracks(d.RootElement); });
        return pages.SelectMany(p => p).ToList();
    }

    private static List<RemoteTrack> PageTracks(JsonElement page)
    {
        var res = new List<RemoteTrack>();
        if (!page.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return res;
        foreach (var e in items.EnumerateArray())
        {
            // /me/tracks y las listas viejas: {"track":{..}}; /playlists/{id}/items: {"item":{..}}
            var t = e.TryGetProperty("item", out var i) && i.ValueKind == JsonValueKind.Object ? i : e.TryGetProperty("track", out var tr) ? tr : default;
            if (t.ValueKind == JsonValueKind.Object && ParseTrack(t) is { } rt) res.Add(rt);
        }
        return res;
    }

    /// <summary>Un objeto track de Spotify -> <see cref="RemoteTrack"/>; null si es local, un episodio o le falta lo esencial.</summary>
    public static RemoteTrack? ParseTrack(JsonElement t)
    {
        if (t.ValueKind != JsonValueKind.Object) return null;
        if (t.TryGetProperty("is_local", out var loc) && loc.ValueKind == JsonValueKind.True) return null;
        if (t.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String && ty.GetString() != "track") return null;
        var id = Str(t, "id"); var name = Str(t, "name");
        if (id is null || name is null) return null;
        var artists = t.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array
            ? string.Join(", ", a.EnumerateArray().Select(x => Str(x, "name")).Where(s => !string.IsNullOrEmpty(s))) : "";
        string? album = null, cover = null;
        if (t.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object)
        {
            album = Str(al, "name");
            if (al.TryGetProperty("images", out var im) && im.ValueKind == JsonValueKind.Array && im.GetArrayLength() > 0)
            {   // anchas primero: la de ~300 px alcanza para la lista y la portada
                var pick = im.EnumerateArray().FirstOrDefault(x => x.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number && w.GetInt32() <= 700);
                cover = Str(pick.ValueKind == JsonValueKind.Object ? pick : im[0], "url");
            }
        }
        var ms = t.TryGetProperty("duration_ms", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0;
        string? isrc = t.TryGetProperty("external_ids", out var ex) && ex.ValueKind == JsonValueKind.Object ? Str(ex, "isrc") : null;
        return new RemoteTrack("spotify", id, name, artists, album, ms, isrc, cover);
    }

    private static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
