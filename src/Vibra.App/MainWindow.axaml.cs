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
        // El seek se aplica al soltar, no mientras se arrastra (el valor sigue a la posición real si no).
        SeekSlider.AddHandler(PointerPressedEvent, (_, _) => Vm.Seeking = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        SeekSlider.AddHandler(PointerReleasedEvent, (_, _) => { Vm.SeekTo(SeekSlider.Value); Vm.Seeking = false; }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Elegí una carpeta con música", AllowMultiple = false });
        if (r.Count > 0 && r[0].TryGetLocalPath() is { } p) await Vm.ScanAsync(p);
    }
}
