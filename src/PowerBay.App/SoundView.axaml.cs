using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace PowerBay.App;

public partial class SoundView : UserControl
{
    public SoundView()
    {
        InitializeComponent();
        ImportButton.Click += OnImport;
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SoundViewModel vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Elegí un ParametricEQ.txt de AutoEq"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.T("Texto")) { Patterns = ["*.txt"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) vm.ImportAutoEq(p);
    }
}
