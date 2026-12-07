using PowerBay.Library;

namespace PowerBay.Playback;

public enum RepeatMode { Off, All, One }

/// <summary>Cola de reproducción: lista, orden (normal o aleatorio), posición actual y repetición. Sin audio.</summary>
public sealed class PlayQueue(Random? rng = null)
{
    private readonly Random _rng = rng ?? Random.Shared;
    private readonly List<TrackRow> _items = [];
    private List<int> _order = [];   // orden de reproducción: índices en _items
    private int _pos = -1;           // posición en _order
    private bool _shuffle;

    public RepeatMode Repeat { get; set; }
    public int Count => _items.Count;
    public TrackRow? Current => _pos >= 0 && _pos < _order.Count ? _items[_order[_pos]] : null;
    /// <summary>Posición de la pista actual en el orden de reproducción (-1 si no hay).</summary>
    public int Position => _pos;
    /// <summary>Pistas en orden de reproducción.</summary>
    public IReadOnlyList<TrackRow> Items => _order.Select(i => _items[i]).ToList();

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            if (_shuffle == value) return;
            _shuffle = value;
            var cur = _pos >= 0 ? _order[_pos] : -1;
            Reorder(cur);
        }
    }

    /// <summary>Reemplaza la cola y empieza en <paramref name="start"/> (índice de la lista dada).</summary>
    public void Set(IEnumerable<TrackRow> tracks, int start = 0)
    {
        _items.Clear();
        _items.AddRange(tracks);
        if (_items.Count == 0) { _order = []; _pos = -1; return; }
        Reorder(Math.Clamp(start, 0, _items.Count - 1));
    }

    /// <summary>Restaura una cola guardada: <paramref name="inPlayOrder"/> ya está en orden de reproducción; no se vuelve a barajar.</summary>
    public void Restore(IEnumerable<TrackRow> inPlayOrder, int pos, bool shuffle, RepeatMode repeat)
    {
        _items.Clear(); _items.AddRange(inPlayOrder);
        _order = Enumerable.Range(0, _items.Count).ToList();
        _shuffle = shuffle; Repeat = repeat;
        _pos = _items.Count == 0 ? -1 : Math.Clamp(pos, 0, _items.Count - 1);
    }

    public void Clear() { _items.Clear(); _order = []; _pos = -1; }

    /// <summary>Agrega al final del orden de reproducción.</summary>
    public void Add(TrackRow t)
    {
        _items.Add(t);
        _order.Add(_items.Count - 1);
        if (_pos < 0) _pos = 0;
    }

    /// <summary>Inserta justo después de la pista actual ("reproducir a continuación").</summary>
    public void PlayNext(TrackRow t)
    {
        _items.Add(t);
        _order.Insert(_pos + 1, _items.Count - 1);
        if (_pos < 0) _pos = 0;
    }

    /// <summary>Quita la pista en la posición dada del orden. Devuelve true si era la actual.</summary>
    public bool RemoveAt(int orderPos)
    {
        if (orderPos < 0 || orderPos >= _order.Count) return false;
        var idx = _order[orderPos];
        _order.RemoveAt(orderPos);
        _items.RemoveAt(idx);
        for (var i = 0; i < _order.Count; i++) if (_order[i] > idx) _order[i]--;
        var wasCurrent = orderPos == _pos;
        if (orderPos < _pos) _pos--;
        if (_pos >= _order.Count) _pos = _order.Count - 1;
        return wasCurrent;
    }

    /// <summary>Mueve un elemento del orden de reproducción; la pista actual sigue siendo la misma.</summary>
    public bool Move(int from, int to)
    {
        if (from < 0 || to < 0 || from >= _order.Count || to >= _order.Count || from == to) return false;
        var cur = _pos >= 0 ? _order[_pos] : -1;
        var v = _order[from]; _order.RemoveAt(from); _order.Insert(to, v);
        if (cur >= 0) _pos = _order.IndexOf(cur);
        return true;
    }

    /// <summary>Deja solo la pista actual.</summary>
    public void KeepCurrentOnly()
    {
        if (_pos < 0) return;
        var cur = _items[_order[_pos]];
        _items.Clear(); _items.Add(cur); _order = [0]; _pos = 0;
    }

    public bool MoveTo(int orderPos)
    {
        if (orderPos < 0 || orderPos >= _order.Count) return false;
        _pos = orderPos;
        return true;
    }

    /// <summary>Qué suena después de la actual cuando termina sola (respeta repetir una).</summary>
    public TrackRow? PeekNext()
    {
        if (_pos < 0) return null;
        if (Repeat == RepeatMode.One) return Current;
        if (_pos + 1 < _order.Count) return _items[_order[_pos + 1]];
        return Repeat == RepeatMode.All ? _items[_order[0]] : null;
    }

    /// <summary>Avance automático (fin de pista): igual que <see cref="PeekNext"/> pero mueve la posición.</summary>
    public bool AdvanceAuto()
    {
        if (_pos < 0) return false;
        if (Repeat == RepeatMode.One) return true;
        return Step(+1);
    }

    /// <summary>Botón "siguiente": avanza aunque sea repetir una.</summary>
    public bool MoveNext() => _pos >= 0 && Step(+1);
    public bool MovePrevious() => _pos >= 0 && Step(-1);

    private bool Step(int d)
    {
        var p = _pos + d;
        if (p >= _order.Count) { if (Repeat != RepeatMode.All) return false; p = 0; }
        else if (p < 0) { if (Repeat != RepeatMode.All) return false; p = _order.Count - 1; }
        _pos = p;
        return true;
    }

    // Reconstruye _order. Con shuffle: la pista 'cur' queda primera y el resto al azar (Fisher-Yates).
    private void Reorder(int cur)
    {
        var o = Enumerable.Range(0, _items.Count).ToList();
        if (_shuffle)
        {
            for (var i = o.Count - 1; i > 0; i--) { var j = _rng.Next(i + 1); (o[i], o[j]) = (o[j], o[i]); }
            if (cur >= 0) { o.Remove(cur); o.Insert(0, cur); }
        }
        _order = o;
        _pos = cur >= 0 ? o.IndexOf(cur) : (o.Count > 0 ? 0 : -1);
    }
}
