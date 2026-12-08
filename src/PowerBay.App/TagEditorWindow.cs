using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PowerBay.Library;

namespace PowerBay.App;

/// <summary>Editor de etiquetas básicas de una pista (TagLibSharp). Escribe en el archivo; la biblioteca se actualiza al reescanear.</summary>
public sealed class TagEditorWindow : Window
{
    private readonly string _path;
    private readonly TextBox _title = new(), _artist = new(), _album = new(), _albumArtist = new(), _genre = new(), _year = new(), _track = new();
    private readonly TextBlock _msg = new() { Foreground = Avalonia.Media.Brushes.OrangeRed };

    public TagEditorWindow(TrackRow t)
    {
        _path = t.Path;
        Title = Loc.T("Editar etiquetas"); Width = 480; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        try
        {
            using var f = TagLib.File.Create(_path);
            _title.Text = f.Tag.Title; _artist.Text = f.Tag.FirstPerformer; _album.Text = f.Tag.Album; _albumArtist.Text = f.Tag.FirstAlbumArtist;
            _genre.Text = f.Tag.FirstGenre; _year.Text = f.Tag.Year == 0 ? "" : f.Tag.Year.ToString(); _track.Text = f.Tag.Track == 0 ? "" : f.Tag.Track.ToString();
        }
        catch (Exception ex) { _msg.Text = Loc.T("No se pudo leer: ") + ex.Message; }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*"), RowSpacing = 8, Margin = new Thickness(16) };
        string[] labels = [.. new[] { "Título", "Artista", "Álbum", "Artista del álbum", "Género", "Año", "Pista n.º" }.Select(Loc.T)];
        TextBox[] boxes = [_title, _artist, _album, _albumArtist, _genre, _year, _track];
        for (var i = 0; i < labels.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(l, i); grid.Children.Add(l);
            Grid.SetRow(boxes[i], i); Grid.SetColumn(boxes[i], 1); grid.Children.Add(boxes[i]);
        }
        var save = new Button { Content = Loc.T("Guardar"), IsDefault = true };
        var cancel = new Button { Content = Loc.T("Cancelar"), IsCancel = true };
        save.Click += (_, _) => { if (Save()) Close(true); };
        cancel.Click += (_, _) => Close(false);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetRow(_msg, labels.Length); Grid.SetColumnSpan(_msg, 2); grid.Children.Add(_msg);
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetRow(bar, labels.Length + 1); Grid.SetColumnSpan(bar, 2); grid.Children.Add(bar);
        Content = grid;
    }

    private bool Save()
    {
        if (!uint.TryParse(string.IsNullOrWhiteSpace(_year.Text) ? "0" : _year.Text, out var year) || !uint.TryParse(string.IsNullOrWhiteSpace(_track.Text) ? "0" : _track.Text, out var track))
        { _msg.Text = Loc.T("Año y pista deben ser números."); return false; }
        try
        {
            using var f = TagLib.File.Create(_path);
            f.Tag.Title = Nz(_title.Text); f.Tag.Performers = Nz(_artist.Text) is { } a ? [a] : [];
            f.Tag.Album = Nz(_album.Text); f.Tag.AlbumArtists = Nz(_albumArtist.Text) is { } aa ? [aa] : [];
            f.Tag.Genres = Nz(_genre.Text) is { } g ? [g] : []; f.Tag.Year = year; f.Tag.Track = track;
            f.Save();
            return true;
        }
        catch (Exception ex) { _msg.Text = Loc.T("No se pudo guardar (¿archivo en uso o de solo lectura?): ") + ex.Message; return false; }
    }

    private static string? Nz(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
