using System.Text.Json;
using System.Xml;

namespace PowerBay.Streaming;

/// <summary>
/// TIDAL API v2 (JSON:API, solo metadatos). Forma nativa de TIDAL: Authorization Code + PKCE con solo el Client ID (sin secret);
/// el usuario inicia sesión en login.tidal.com y el redirect vuelve a <see cref="RedirectUri"/>, que hay que registrar en la app del portal.
/// </summary>
public sealed class TidalApi(HttpClient http) : IMusicService
{
    public const int Port = 53683;
    public static string RedirectUri => $"http://127.0.0.1:{Port}/callback";
    private const string Scopes = "user.read collection.read playlists.read search.read";
    private const string AuthorizeUrl = "https://login.tidal.com/authorize", TokenUrl = "https://auth.tidal.com/v1/oauth2/token", Api = "https://openapi.tidal.com/v2";

    private string _id = "";
    private OAuthTokens? _tok;
    private readonly SemaphoreSlim _refreshLock = new(1);
    private string _country = "US";
    // TIDAL rechazó la sesión: hasta volver a conectar, cada pedido lo dice así y no con un "no está conectado" que confunde
    private bool _expired;
    private const string Expired = "La sesión de TIDAL venció; volvé a conectar.";
    private string NotConnected => _expired ? Expired : "TIDAL no está conectado.";

    public string Name => "TIDAL";
    string IMusicService.Id => "tidal";
    public bool SignedIn => _tok?.Refresh is not null;
    public event Action<string?>? RefreshTokenChanged;
    /// <summary>Se dispara cuando TIDAL rechaza el refresh token: la sesión venció o la revocaron y hay que volver a conectar.</summary>
    public event Action? SessionExpired;

    public void Configure(string clientId, string? refreshToken)
    {
        _id = clientId.Trim(); _expired = false;
        _tok = refreshToken is null ? null : new OAuthTokens("", DateTimeOffset.MinValue, refreshToken);
    }

    public void SignOut() { _tok = null; _id = ""; RefreshTokenChanged?.Invoke(null); }   // _expired sigue: si la sesión venció, lo que se pida después lo dice

    public async Task SignInAsync(Action<string> openBrowser, CancellationToken ct = default)
    {
        if (_id.Length == 0) throw new ServiceException("Falta el Client ID.");
        var state = OAuth.RandomUrlSafe(16);
        var verifier = OAuth.RandomUrlSafe(48);
        var url = $"{AuthorizeUrl}?response_type=code&client_id={Uri.EscapeDataString(_id)}&redirect_uri={Uri.EscapeDataString(RedirectUri)}&scope={Uri.EscapeDataString(Scopes)}" +
                  $"&code_challenge_method=S256&code_challenge={OAuth.Challenge(verifier)}&state={state}";
        var waiting = OAuth.WaitForCodeAsync(Port, state, ct);
        openBrowser(url);
        var code = await waiting;
        try
        {
            _tok = await OAuth.TokenAsync(http, TokenUrl, [new("grant_type", "authorization_code"), new("client_id", _id), new("code", code), new("redirect_uri", RedirectUri), new("code_verifier", verifier)], null, null, ct);
        }
        catch (ServiceException ex) { throw new ServiceException("TIDAL rechazó el inicio de sesión: " + ex.Message); }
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
            try { _tok = await OAuth.TokenAsync(http, TokenUrl, [new("grant_type", "refresh_token"), new("refresh_token", _tok.Refresh!), new("client_id", _id)], null, _tok.Refresh, ct); }
            // solo un rechazo cierra la sesión: con TIDAL caído o pidiendo bajar el ritmo el token sigue valiendo (sin red ni siquiera llega acá)
            catch (ServiceException ex) when (!ex.Transient) { _tok = null; _expired = true; RefreshTokenChanged?.Invoke(null); SessionExpired?.Invoke(); throw new ServiceException(Expired + " (" + ex.Message + ")"); }
            catch (ServiceException ex) { throw new ServiceException("TIDAL: " + ex.Message, ex.Status); }
            RefreshTokenChanged?.Invoke(_tok.Refresh);
            return _tok.Access;
        }
        finally { _refreshLock.Release(); }
    }

    private async Task<JsonDocument> GetAsync(string pathOrUrl, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Absolute(pathOrUrl));
        req.Headers.Authorization = new("Bearer", await AccessAsync(ct));
        req.Headers.Accept.ParseAdd("application/vnd.api+json");
        using var res = await http.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new ServiceException("TIDAL: " + OAuth.ErrorText(json, (int)res.StatusCode), (int)res.StatusCode);
        return JsonDocument.Parse(json);
    }

    /// <summary>links.next llega relativo a la raíz de la API ("/playlists/…?page[cursor]=…"), a veces con "/v2" delante.</summary>
    public static string Absolute(string p) =>
        p.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? p : Api + (p.StartsWith("/v2/", StringComparison.Ordinal) ? p[3..] : p);

    /// <summary>Nombre del usuario conectado; también fija el país que piden casi todos los pedidos.</summary>
    public async Task<string> MeAsync(CancellationToken ct = default)
    {
        using var d = await GetAsync("/users/me", ct);
        var a = d.RootElement.GetProperty("data").GetProperty("attributes");
        if (Str(a, "country") is { Length: 2 } c) _country = c;
        return Str(a, "username") ?? Str(a, "firstName") ?? "usuario de TIDAL";
    }

    public async Task<IReadOnlyList<RemoteTrack>> SearchAsync(string query, CancellationToken ct = default)
    {
        using var d = await GetAsync($"/searchResults/{Uri.EscapeDataString(query)}/relationships/tracks?countryCode={_country}", ct);
        return await TracksAsync(Ids(d.RootElement).ToList(), ct);
    }

    public async Task<IReadOnlyList<RemoteList>> ListsAsync(CancellationToken ct = default)
    {
        var res = new List<RemoteList> { new("liked", "Canciones que me gustan", 0) };
        var next = $"/playlists?filter[owners.id]=me&countryCode={_country}";
        for (var pages = 0; next is not null && pages < 10; pages++)
        {
            using var d = await GetAsync(next, ct);
            foreach (var p in d.RootElement.GetProperty("data").EnumerateArray())
            {
                var a = p.GetProperty("attributes");
                res.Add(new RemoteList(Str(p, "id") ?? "", Str(a, "name") ?? "(sin nombre)", a.TryGetProperty("numberOfTrackItems", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0));
            }
            next = Next(d.RootElement);
        }
        return res;
    }

    public async Task<IReadOnlyList<RemoteTrack>> ListTracksAsync(string listId, CancellationToken ct = default)
    {
        var ids = new List<string>();
        var next = listId == "liked" ? $"/userCollectionTracks/me/relationships/items?countryCode={_country}"
                                     : $"/playlists/{Uri.EscapeDataString(listId)}/relationships/items?countryCode={_country}";
        for (var pages = 0; next is not null && pages < 25 && ids.Count < 1000; pages++)
        {
            using var d = await GetAsync(next, ct);
            ids.AddRange(Ids(d.RootElement));
            next = Next(d.RootElement);
        }
        return await TracksAsync(ids, ct);
    }

    /// <summary>Resuelve ids de pista a metadatos completos (artistas y álbum), de a 20 por pedido, conservando el orden.</summary>
    public async Task<IReadOnlyList<RemoteTrack>> TracksAsync(IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        var byId = new Dictionary<string, RemoteTrack>();
        foreach (var chunk in ids.Distinct().Chunk(20))
        {
            using var d = await GetAsync($"/tracks?countryCode={_country}&include=artists,albums&filter[id]={string.Join(",", chunk)}", ct);
            foreach (var t in ParseTracks(d.RootElement)) byId[t.Id] = t;
        }
        return ids.Where(byId.ContainsKey).Select(i => byId[i]).ToList();
    }

    private static IEnumerable<string> Ids(JsonElement doc) =>
        doc.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray().Where(e => Str(e, "type") == "tracks").Select(e => Str(e, "id")!).Where(i => i is not null)   // las listas pueden traer videos
            : [];

    private static string? Next(JsonElement doc) =>
        doc.TryGetProperty("links", out var l) && l.ValueKind == JsonValueKind.Object && l.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;

    /// <summary>Documento JSON:API de /tracks (con include=artists,albums) -> pistas.</summary>
    public static IReadOnlyList<RemoteTrack> ParseTracks(JsonElement doc)
    {
        var artists = new Dictionary<string, string>(); var albums = new Dictionary<string, string>();
        if (doc.TryGetProperty("included", out var inc) && inc.ValueKind == JsonValueKind.Array)
            foreach (var e in inc.EnumerateArray())
            {
                if (!e.TryGetProperty("attributes", out var a) || Str(e, "id") is not { } id) continue;
                switch (Str(e, "type"))
                {
                    case "artists" when Str(a, "name") is { } n: artists[id] = n; break;
                    case "albums" when Str(a, "title") is { } t: albums[id] = t; break;
                }
            }
        var res = new List<RemoteTrack>();
        if (!doc.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return res;
        foreach (var t in data.EnumerateArray())
        {
            if (Str(t, "id") is not { } id || !t.TryGetProperty("attributes", out var a) || Str(a, "title") is not { } title) continue;
            var version = Str(a, "version");
            if (!string.IsNullOrEmpty(version)) title += $" ({version})";
            var names = Related(t, "artists").Select(i => artists.GetValueOrDefault(i)).Where(s => !string.IsNullOrEmpty(s));
            var album = Related(t, "albums").Select(i => albums.GetValueOrDefault(i)).FirstOrDefault(s => !string.IsNullOrEmpty(s));
            res.Add(new RemoteTrack("tidal", id, title, string.Join(", ", names), album, DurationMs(Str(a, "duration")), Str(a, "isrc"), null));
        }
        return res;
    }

    private static IEnumerable<string> Related(JsonElement resource, string rel) =>
        resource.TryGetProperty("relationships", out var rs) && rs.TryGetProperty(rel, out var r) && r.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray().Select(x => Str(x, "id")!).Where(i => i is not null) : [];

    /// <summary>"PT3M45S" -> 225000. 0 si no se entiende.</summary>
    public static long DurationMs(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return 0;
        try { return (long)XmlConvert.ToTimeSpan(iso).TotalMilliseconds; } catch (FormatException) { return 0; }
    }

    private static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
