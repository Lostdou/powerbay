using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PowerBay.Library;

namespace PowerBay.App;

public sealed record LyricItem(string Text, TimeSpan Time);
public sealed record BookmarkItem(BookmarkRow Row)
{
    public string Text => TrackItem.Fmt(TimeSpan.FromMilliseconds(Row.PositionMs));
}

/// <summary>Letra de la pista actual (sincronizada o plana) y sus marcadores.</summary>
public sealed partial class LyricsViewModel(PlaylistStore store) : ObservableObject
{
    private IReadOnlyList<LyricLine> _synced = [];
    private long? _trackId;
    private int _gen;

    public ObservableCollection<LyricItem> Lines { get; } = [];
    public ObservableCollection<BookmarkItem> Bookmarks { get; } = [];
    [ObservableProperty] private int _currentIndex = -1;
    [ObservableProperty] private string _plain = "";
    [ObservableProperty] private string _info = Loc.T("Sin pista");

    public bool HasSynced => Lines.Count > 0;

    public async void SetTrack(TrackRow? t)
    {
        var gen = ++_gen;
        _trackId = t?.Id;
        Lines.Clear(); Plain = ""; CurrentIndex = -1; _synced = [];
        RefreshBookmarks();
        if (t is null) { Info = Loc.T("Sin pista"); return; }
        Info = Loc.T("Buscando letra…");
        var (synced, plain) = await Task.Run(() => Lyrics.Load(t.Path));
        if (gen != _gen) return;
        _synced = synced;
        foreach (var l in synced) Lines.Add(new(l.Text, l.Time));
        Plain = plain ?? "";
        Info = Loc.T(synced.Count > 0 ? "Letra sincronizada" : plain is not null ? "Letra (sin sincronizar)" : "Sin letra. Podés poner un archivo .lrc con el mismo nombre junto a la pista.");
        OnPropertyChanged(nameof(HasSynced));
    }

    public void Tick(TimeSpan pos)
    {
        if (_synced.Count == 0) return;
        var i = Lyrics.IndexAt(_synced, pos);
        if (i != CurrentIndex) CurrentIndex = i;
    }

    public void AddBookmark(TimeSpan pos)
    {
        if (_trackId is not { } id) return;
        store.AddBookmark(id, (long)pos.TotalMilliseconds);
        RefreshBookmarks();
    }

    public void DeleteBookmark(BookmarkItem b) { store.DeleteBookmark(b.Row.Id); RefreshBookmarks(); }

    private void RefreshBookmarks()
    {
        Bookmarks.Clear();
        if (_trackId is { } id) foreach (var b in store.Bookmarks(id)) Bookmarks.Add(new(b));
    }
}
