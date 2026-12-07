using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Vibra.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    private static async Task ScanThenPlay(MainViewModel vm, string folder, bool play)
    {
        await vm.ScanAsync(folder);   // corre en el hilo de UI: las propiedades se tocan ahí
        if (play) vm.AutoPlayFirst();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            desktop.MainWindow = new MainWindow { DataContext = vm };
            SmtcService? smtc = null;
            try { smtc = new SmtcService(vm); } catch { /* sin SMTC (p. ej. Windows N sin Media Feature Pack): la app sigue */ }
            desktop.Exit += (_, _) => { smtc?.Dispose(); vm.Dispose(); };
            // --scan <carpeta>: escanea al abrir (atajo para pruebas)
            var i = Array.IndexOf(desktop.Args ?? [], "--scan");
            if (i >= 0 && i + 1 < desktop.Args!.Length) _ = ScanThenPlay(vm, desktop.Args[i + 1], desktop.Args.Contains("--autoplay"));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
