using CommunityToolkit.Mvvm.ComponentModel;
using PowerBay.Library;

namespace PowerBay.App;

public sealed partial class AppearanceViewModel : ObservableObject
{
    private readonly SettingsStore _s;

    public IReadOnlyList<string> Themes => ThemeService.ThemeNames;
    public IReadOnlyList<string> Accents => ThemeService.AccentNames;

    [ObservableProperty] private string _theme;
    [ObservableProperty] private string _accent;
    [ObservableProperty] private bool _trayIcon;
    [ObservableProperty] private bool _closeToTray;

    public AppearanceViewModel(SettingsStore s)
    {
        _s = s;
        _theme = s.Get("theme") is { } t && ThemeService.ThemeNames.Contains(t) ? t : "Oscuro";
        _accent = s.Get("accent") is { } a && ThemeService.AccentNames.Contains(a) ? a : "Blanco";
        _trayIcon = s.GetBool("tray", true);
        _closeToTray = s.GetBool("closeToTray", false);
        ThemeService.Apply(_theme, _accent);
    }

    partial void OnThemeChanged(string value) { _s.Set("theme", value); ThemeService.Apply(value, Accent); }
    partial void OnAccentChanged(string value) { _s.Set("accent", value); ThemeService.Apply(Theme, value); }
    partial void OnTrayIconChanged(bool value) { _s.SetBool("tray", value); if (!value) CloseToTray = false; }
    partial void OnCloseToTrayChanged(bool value) { _s.SetBool("closeToTray", value); if (value) TrayIcon = true; }
}
