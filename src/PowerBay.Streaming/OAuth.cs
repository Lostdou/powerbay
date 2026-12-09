using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PowerBay.Streaming;

/// <summary>Error de una API de servicio (Spotify/Tidal) con un mensaje que se puede mostrar tal cual. <see cref="Status"/>: el HTTP de la respuesta, 0 si no viene de una.</summary>
public sealed class ServiceException(string message, int status = 0) : Exception(message)
{
    public int Status { get; } = status;
    /// <summary>El servicio está caído o pide bajar el ritmo: no dice nada de la sesión y más tarde puede andar.</summary>
    public bool Transient => Status is >= 500 or 429;
}

public sealed record OAuthTokens(string Access, DateTimeOffset Expires, string? Refresh)
{
    public bool Fresh => Expires > DateTimeOffset.UtcNow.AddMinutes(1);
}

/// <summary>Piezas comunes de OAuth: PKCE, receptor del redirect en 127.0.0.1 y el POST al endpoint de tokens.</summary>
public static class OAuth
{
    public static string RandomUrlSafe(int bytes)
    {
        var b = RandomNumberGenerator.GetBytes(bytes);
        return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Espera en http://127.0.0.1:puerto/callback la redirección del navegador y devuelve el <c>code</c>. Comprueba <c>state</c>.
    /// Usa un socket propio (HttpListener pide permisos de URL en algunas máquinas).
    /// </summary>
    public static async Task<string> WaitForCodeAsync(int port, string state, CancellationToken ct)
    {
        var l = new TcpListener(IPAddress.Loopback, port);
        try { l.Start(); }
        catch (SocketException) { throw new ServiceException($"El puerto {port} está ocupado; cerrá lo que lo use e intentá de nuevo."); }
        try
        {
            while (true)
            {
                using var c = await l.AcceptTcpClientAsync(ct);
                c.ReceiveTimeout = c.SendTimeout = 5000;
                var s = c.GetStream();
                var buf = new byte[8192]; var n = 0;
                try
                {
                    while (n < buf.Length)
                    {
                        var r = await s.ReadAsync(buf.AsMemory(n), ct);
                        if (r == 0) break;
                        n += r;
                        if (Encoding.ASCII.GetString(buf, 0, n).Contains("\r\n\r\n")) break;
                    }
                }
                catch (IOException) { continue; }
                var line = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0].Split(' ');   // GET /callback?code=..&state=.. HTTP/1.1
                if (line.Length < 2 || !line[1].StartsWith("/callback", StringComparison.Ordinal)) { await Reply(s, 404, "No encontrado", ct); continue; }
                var q = ParseQuery(line[1]);
                string? err = null, code = null;
                if (!q.TryGetValue("state", out var st) || st != state) err = "Respuesta con state inválido.";
                else if (q.TryGetValue("error", out var e)) err = q.TryGetValue("error_description", out var d) ? $"{e}: {d}" : e;
                else if (!q.TryGetValue("code", out code) || code.Length == 0) err = "La respuesta no trae código.";
                await Reply(s, err is null ? 200 : 400, err is null ? "Listo. Ya podés volver a PowerBay y cerrar esta pestaña." : "No se pudo iniciar sesión: " + err, ct);
                return err is null ? code! : throw new ServiceException(err);
            }
        }
        finally { l.Stop(); }
    }

    public static Dictionary<string, string> ParseQuery(string target)
    {
        var d = new Dictionary<string, string>();
        var i = target.IndexOf('?');
        if (i < 0) return d;
        foreach (var kv in target[(i + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = kv.Split('=', 2);
            d[Uri.UnescapeDataString(p[0].Replace('+', ' '))] = p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "";
        }
        return d;
    }

    private static async Task Reply(NetworkStream s, int code, string text, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>PowerBay</title><body style=\"font:18px system-ui;background:#141414;color:#eee;display:grid;place-items:center;height:100vh;margin:0\"><p>{WebUtility.HtmlEncode(text)}</p>");
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        try { await s.WriteAsync(head, ct); await s.WriteAsync(body, ct); await s.FlushAsync(ct); } catch (IOException) { /* el navegador cerró */ }
    }

    /// <summary>POST application/x-www-form-urlencoded al endpoint de tokens. <paramref name="basic"/>: "id:secret" para la cabecera Basic.</summary>
    public static async Task<OAuthTokens> TokenAsync(HttpClient http, string url, IEnumerable<KeyValuePair<string, string>> form, string? basic, string? previousRefresh, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        if (basic is not null) req.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(basic)));
        using var res = await http.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new ServiceException(ErrorText(json, (int)res.StatusCode), (int)res.StatusCode);
        return ParseTokens(json, previousRefresh);
    }

    public static OAuthTokens ParseTokens(string json, string? previousRefresh)
    {
        using var d = JsonDocument.Parse(json);
        var r = d.RootElement;
        var access = r.TryGetProperty("access_token", out var a) ? a.GetString() : null;
        if (string.IsNullOrEmpty(access)) throw new ServiceException("El servicio no devolvió un token.");
        var secs = r.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 3600;
        var refresh = r.TryGetProperty("refresh_token", out var rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() : previousRefresh;   // un refresh puede no repetirse
        return new OAuthTokens(access, DateTimeOffset.UtcNow.AddSeconds(secs), refresh);
    }

    /// <summary>Texto corto de un error de API, sea de OAuth, de Spotify ({"error":{"message"}}) o JSON:API ({"errors":[{"detail"}]}).</summary>
    public static string ErrorText(string json, int status)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var r = d.RootElement;
            if (r.TryGetProperty("error_description", out var ed) && ed.ValueKind == JsonValueKind.String) return ed.GetString()!;
            if (r.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.String) return e.GetString()!;
                if (e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) return m.GetString()!;
            }
            if (r.TryGetProperty("errors", out var es) && es.ValueKind == JsonValueKind.Array && es.GetArrayLength() > 0)
            {
                var f = es[0];
                foreach (var k in new[] { "detail", "title", "code" })
                    if (f.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString()!;
            }
        }
        catch (JsonException) { /* no era JSON */ }
        return $"HTTP {status}";
    }
}
