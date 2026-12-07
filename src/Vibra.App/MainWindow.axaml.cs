using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Vibra.Library;

namespace Vibra.App;

public partial class MainWindow : Window
{
    private MainViewModel Vm => (MainViewModel)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
        TrackList.DoubleTapped += (_, _) => { if (TrackList.SelectedItem is TrackItem t) Vm.PlayTrack(t); };
        GroupList.DoubleTapped += (_, _) => { if (GroupList.SelectedItem is GroupRow g) Vm.OpenGroup(g); };
        QueueList.DoubleTapped += (_, _) => { if (QueueList.SelectedIndex >= 0) Vm.PlayQueueAt(QueueList.SelectedIndex); };
        AddFolderButton.Click += OnAddFolder;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.ShowVisualizer)) SyncViz(); };
            vm.Visual.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(VisualizerViewModel.UseProjectM)) SyncViz(); };
        };
        // El seek se aplica al soltar, no mientras se arrastra (el valor sigue a la posición real si no).
        SeekSlider.AddHandler(PointerPressedEvent, (_, _) => Vm.Seeking = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        SeekSlider.AddHandler(PointerReleasedEvent, (_, _) => { Vm.SeekTo(SeekSlider.Value); Vm.Seeking = false; }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private ProjectMHost? _host;

    // El hilo de render de projectM solo existe mientras la página del visualizador está visible en modo projectM.
    private void SyncViz()
    {
        var want = Vm.ShowVisualizer && Vm.Visual.UseProjectM && Vm.Engine is not null;
        if (want && _host is null)
        {
            var dirs = new List<string> { Path.Combine(AppContext.BaseDirectory, "presets"), Path.Combine(Vm.DataDir, "presets") };
            _host = new ProjectMHost { Engine = Vm.Engine, PresetDir = string.Join(';', dirs.Where(Directory.Exists)) };
            _host.VizChanged += v => Vm.Visual.SetViz(v, _host?.Error);
            VizSlot.Child = _host;
        }
        else if (!want && _host is not null)
        {
            VizSlot.Child = null;   // desanclar destruye la ventana nativa y detiene el hilo
            Vm.Visual.SetViz(null, null);
            _host = null;
        }
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Elegí una carpeta con música", AllowMultiple = false });
        if (r.Count > 0 && r[0].TryGetLocalPath() is { } p) await Vm.ScanAsync(p);
    }
}
