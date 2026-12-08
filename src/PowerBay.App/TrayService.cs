using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;

namespace PowerBay.App;

/// <summary>Icono de bandeja con reproducir/pausa, anterior, siguiente, mostrar y salir. Visible según Apariencia → bandeja.</summary>
public sealed class TrayService
{
    public static bool Exiting { get; private set; }

    private readonly TrayIcon _icon;

    public TrayService(MainViewModel vm, IClassicDesktopStyleApplicationLifetime desktop)
    {
        void Show() { desktop.MainWindow?.Show(); desktop.MainWindow?.Activate(); }
        NativeMenuItem Item(string text, Action a) { var i = new NativeMenuItem(text); i.Click += (_, _) => a(); return i; }
        _icon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://PowerBay/Assets/icon.png"))),
            ToolTipText = "PowerBay",
            IsVisible = vm.Appearance.TrayIcon,
            Menu = new NativeMenu
            {
                Item(Loc.T("Mostrar"), Show),
                new NativeMenuItemSeparator(),
                Item(Loc.T("Reproducir / pausa"), () => vm.PlayPauseCommand.Execute(null)),
                Item(Loc.T("Anterior"), () => vm.PreviousCommand.Execute(null)),
                Item(Loc.T("Siguiente"), () => vm.NextCommand.Execute(null)),
                new NativeMenuItemSeparator(),
                Item(Loc.T("Salir"), () => { Exiting = true; desktop.Shutdown(); }),
            },
        };
        _icon.Clicked += (_, _) => Show();
        vm.Appearance.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppearanceViewModel.TrayIcon)) _icon.IsVisible = vm.Appearance.TrayIcon; };
    }

    public void Dispose() => _icon.Dispose();
}
