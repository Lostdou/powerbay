using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerBay.Library;
using PowerBay.Streaming;

namespace PowerBay.App;

/// <summary>Secretos (client secret, refresh tokens) cifrados con DPAPI del usuario de Windows antes de entrar a la base de ajustes.</summary>
static class Vault
{
    public static string Seal(string s) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
    public static string? Open(string? sealedText)
    {
        if (string.IsNullOrEmpty(sealedText)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedText), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }   // otro usuario o equipo: se pide conectar de nuevo
    }
}

/// <summary>
/// Una cuenta de servicio en Ajustes: campos de credenciales mientras no hay sesión; con sesión, solo "Cerrar sesión".
/// Las credenciales se validan contra el servicio antes de ocultar los campos.
/// </summary>
public abstract partial class AccountViewModel : ObservableObject
{
    private readonly SettingsStore _s;
    private readonly string _key;
    private CancellationTokenSource? _cts;

    protected AccountViewModel(SettingsStore s, string key) { _s = s; _key = key; }

    public abstract string Title { get; }
    public abstract bool NeedsSecret { get; }
    public abstract string RedirectUri { get; }
    public abstract string PortalUrl { get; }
    public abstract string Help { get; }
    public abstract IMusicService Service { get; }

    [ObservableProperty] private string _clientId = "";
    [ObservableProperty] private string _clientSecret = "";
    [ObservableProperty] private bool _connected;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _user = "";

    public bool ShowFields => !Connected && !Busy;
    public bool ShowSecret => NeedsSecret && ShowFields;
    public string ConnectedText => Loc.F("Conectado como {0}", User);
    partial void OnConnectedChanged(bool value) { OnPropertyChanged(nameof(ShowFields)); OnPropertyChanged(nameof(ShowSecret)); }
    partial void OnBusyChanged(bool value) { OnPropertyChanged(nameof(ShowFields)); OnPropertyChanged(nameof(ShowSecret)); }
    partial void OnUserChanged(string value) => OnPropertyChanged(nameof(ConnectedText));

    /// <summary>Carga las credenciales de la API y, si hay un login previo, comprueba que sigue vivo (sin abrir el navegador).</summary>
    protected abstract void Apply(string clientId, string secret, string? refresh);
    /// <summary>Valida las credenciales, pide el login al usuario y devuelve su nombre.</summary>
    protected abstract Task<string> SignInAsync(Action<string> openBrowser, CancellationToken ct);
    protected abstract Task<string> WhoAsync(CancellationToken ct);
    protected abstract void ClearSession();
    protected void SaveRefresh(string? token)
    {
        if (token is null) _s.Set($"{_key}.refresh", ""); else _s.Set($"{_key}.refresh", Vault.Seal(token));
    }

    /// <summary>
    /// El servicio rechazó la sesión con la app abierta: la cuenta vuelve a pedir conectar. Sin esto seguía "Conectado como…"
    /// y sus listas mandaban a Cuentas, que también decía conectado. Llega de cualquier hilo (las páginas se piden en paralelo).
    /// </summary>
    protected void OnSessionExpired() => Dispatcher.UIThread.Post(() =>
    {
        if (!Connected) return;   // al abrir la app, RestoreAsync ya informa el fallo
        Connected = false; User = ""; (ClientId, ClientSecret) = Saved();
        Message = Loc.T("La sesión venció; volvé a conectar.");
    });

    /// <summary>El Client ID y el Client Secret guardados: con ellos vienen completos los campos para volver a conectar.</summary>
    private (string Id, string Secret) Saved() => (_s.Get($"{_key}.clientId") ?? "", Vault.Open(_s.Get($"{_key}.secret")) ?? "");

    /// <summary>
    /// Al abrir la app: si quedó una sesión guardada, la retoma y verifica en segundo plano. Solo se borra si el servicio la rechaza:
    /// sin conexión, o con el servicio caído, queda guardada y se vuelve a probar sola cada vez más espaciado (hasta 1 min) hasta que conecte o se cancele.
    /// </summary>
    public async Task RestoreAsync()
    {
        var (id, secret) = Saved();
        var refresh = Vault.Open(_s.Get($"{_key}.refresh"));
        ClientId = id; ClientSecret = secret;
        if (id.Length == 0 || refresh is null || (NeedsSecret && secret.Length == 0)) return;
        Apply(id, secret, refresh);
        Busy = true; Message = Loc.T("Comprobando la sesión…");
        using var cts = _cts = new CancellationTokenSource();   // "Cancelar" deja de reintentar
        var ct = cts.Token;
        try
        {
            for (var wait = 5; ; wait = Math.Min(wait * 2, 60))
            {
                try
                {
                    User = await WhoAsync(ct);
                    Connected = true; Message = ""; ClientId = ""; ClientSecret = "";
                    return;
                }
                catch (Exception ex) when (Unreachable(ex, ct)) { Message = Loc.F("No se pudo llegar a {0}; se vuelve a intentar solo.", Title); }
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Message = Loc.T("Se dejó de intentar. La sesión sigue guardada y se comprueba al volver a abrir PowerBay."); }
        catch (Exception ex) { ClearSession(); Message = Loc.T(ex.Message); }
        finally { Busy = false; _cts = null; }
    }

    // sin red, sin respuesta a tiempo o con el servicio caído: no se sabe si la sesión sigue viva, así que no se borra
    private static bool Unreachable(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or ServiceException { Transient: true } || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    [RelayCommand]
    private async Task Connect()
    {
        if (Busy) return;
        var id = ClientId.Trim(); var secret = ClientSecret.Trim();
        if (id.Length == 0 || (NeedsSecret && secret.Length == 0)) { Message = Loc.T(NeedsSecret ? "Completá el Client ID y el Client Secret." : "Completá el Client ID."); return; }
        Busy = true; Message = Loc.T("Validando y abriendo el navegador… autorizá la app y volvé acá.");
        _cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            Apply(id, secret, null);
            var who = await SignInAsync(url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }), _cts.Token);
            _s.Set($"{_key}.clientId", id);
            if (NeedsSecret) _s.Set($"{_key}.secret", Vault.Seal(secret));
            User = who; Connected = true; Message = "";
            ClientId = ""; ClientSecret = "";
        }
        catch (OperationCanceledException) { ClearSession(); Message = Loc.T("Se canceló o venció el tiempo de espera."); }
        catch (Exception ex) { ClearSession(); Message = Loc.T(ex.Message); }
        finally { Busy = false; _cts?.Dispose(); _cts = null; }
    }

    [RelayCommand] private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void Logout()
    {
        ClearSession();
        foreach (var k in new[] { "clientId", "secret", "refresh" }) _s.Set($"{_key}.{k}", "");
        Connected = false; User = ""; ClientId = ""; ClientSecret = ""; Message = "";
    }
}

public sealed class SpotifyAccount : AccountViewModel
{
    private readonly SpotifyApi _api;
    public SpotifyAccount(SettingsStore s, HttpClient http) : base(s, "spotify")
    {
        _api = new SpotifyApi(http);
        _api.RefreshTokenChanged += SaveRefresh;
        _api.SessionExpired += OnSessionExpired;
    }
    public override string Title => "Spotify";
    public override bool NeedsSecret => true;
    public override string RedirectUri => SpotifyApi.RedirectUri;
    public override string PortalUrl => "https://developer.spotify.com/dashboard";
    public override string Help => Loc.T("Creá una app en el panel de Spotify, agregá este Redirect URI y pegá acá su Client ID y Client Secret.");
    public override IMusicService Service => _api;
    protected override void Apply(string id, string secret, string? refresh) => _api.Configure(id, secret, refresh);
    protected override async Task<string> SignInAsync(Action<string> openBrowser, CancellationToken ct)
    {
        await _api.ValidateCredentialsAsync(ct);
        await _api.SignInAsync(openBrowser, ct);
        return await _api.MeAsync(ct);
    }
    protected override Task<string> WhoAsync(CancellationToken ct) => _api.MeAsync(ct);
    protected override void ClearSession() => _api.SignOut();
}

public sealed class TidalAccount : AccountViewModel
{
    private readonly TidalApi _api;
    public TidalAccount(SettingsStore s, HttpClient http) : base(s, "tidal")
    {
        _api = new TidalApi(http);
        _api.RefreshTokenChanged += SaveRefresh;
        _api.SessionExpired += OnSessionExpired;
    }
    public override string Title => "TIDAL";
    public override bool NeedsSecret => false;   // TIDAL usa PKCE: el Client ID alcanza
    public override string RedirectUri => TidalApi.RedirectUri;
    public override string PortalUrl => "https://developer.tidal.com/dashboard";
    public override string Help => Loc.T("Creá una app en el panel de TIDAL, agregá este Redirect URI y pegá su Client ID. El login se hace en el navegador.");
    public override IMusicService Service => _api;
    protected override void Apply(string id, string secret, string? refresh) => _api.Configure(id, refresh);
    protected override async Task<string> SignInAsync(Action<string> openBrowser, CancellationToken ct)
    {
        await _api.SignInAsync(openBrowser, ct);
        return await _api.MeAsync(ct);
    }
    protected override Task<string> WhoAsync(CancellationToken ct) => _api.MeAsync(ct);
    protected override void ClearSession() => _api.SignOut();
}

/// <summary>Las cuentas de streaming de la app (pantalla Menú ▸ Cuentas).</summary>
public sealed class AccountsViewModel
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    public SpotifyAccount Spotify { get; }
    public TidalAccount Tidal { get; }

    public AccountsViewModel(SettingsStore s)
    {
        Spotify = new SpotifyAccount(s, Http);
        Tidal = new TidalAccount(s, Http);
        _ = Spotify.RestoreAsync();
        _ = Tidal.RestoreAsync();
    }

    public IReadOnlyList<AccountViewModel> Items => [Spotify, Tidal];

    public IEnumerable<IMusicService> Connected => new AccountViewModel[] { Spotify, Tidal }.Where(a => a.Connected).Select(a => a.Service);
}
