using PowerBay.Interop;
using PowerBay.Library;

namespace PowerBay.Playback;

/// <summary>
/// Decide qué suena y cuándo: abre la pista actual, precarga la siguiente (gapless) y, al sondear (<see cref="Tick"/>,
/// ~10 veces/s desde el hilo de UI), detecta que el core cambió de pista por el serial. Todo desde un solo hilo.
/// </summary>
public sealed class PlaybackController(IAudioEngine engine, Action<long>? recordPlay = null)
{
    private int _curSerial, _nextSerial;
    private bool _counted, _endHandled;

    public PlayQueue Queue { get; } = new();
    public bool IsPlaying { get; private set; }

    public event Action<TrackRow?>? TrackChanged;
    public event Action? StateChanged;
    public event Action<TrackRow, string>? TrackFailed;

    public TrackRow? Current => Queue.Current;
    public PlaybackPosition? Now => engine.Now;

    public void Play(IReadOnlyList<TrackRow> tracks, int start = 0, bool shuffle = false)
    {
        Queue.Shuffle = shuffle;
        Queue.Set(tracks, start);
        if (!OpenCurrent()) return;
        SetPlaying(true);
    }

    /// <summary>Carga una cola guardada y deja la pista actual en pausa en <paramref name="position"/>.</summary>
    public void Restore(IReadOnlyList<TrackRow> inPlayOrder, int pos, bool shuffle, RepeatMode repeat, TimeSpan position)
    {
        Queue.Restore(inPlayOrder, pos, shuffle, repeat);
        if (!OpenCurrent()) return;
        if (position > TimeSpan.Zero) engine.Seek(position);
        SetPlaying(false);
    }

    public void Toggle()
    {
        if (Queue.Current is null) return;
        if (engine.State == PlayerState.Ended) { OpenCurrent(); SetPlaying(true); return; }
        SetPlaying(!IsPlaying);
    }

    public void Seek(TimeSpan to) => engine.Seek(to);

    public bool Next()
    {
        if (!Queue.MoveNext()) { return false; }
        return GoCurrent();
    }

    /// <summary>Con más de 3 s reproducidos vuelve al inicio de la pista; si no, a la anterior.</summary>
    public bool Previous()
    {
        if ((engine.Now?.Position ?? TimeSpan.Zero) > TimeSpan.FromSeconds(3)) { engine.Seek(TimeSpan.Zero); return true; }
        return Queue.MovePrevious() ? GoCurrent() : false;
    }

    public bool JumpTo(int orderPos) => Queue.MoveTo(orderPos) && GoCurrent();

    /// <summary>Cambia repetir/aleatorio/quitar y vuelve a precargar la siguiente según el nuevo orden.</summary>
    public void QueueChanged() { if (Queue.Current is not null) PreloadNext(); }

    // ---- edición de la cola ----
    /// <summary>Al final de la cola; si estaba vacía empieza a sonar.</summary>
    public void Enqueue(TrackRow t)
    {
        if (Queue.Count == 0) { Play([t]); return; }
        Queue.Add(t); PreloadNext();
    }

    public void PlayNext(TrackRow t)
    {
        if (Queue.Count == 0) { Play([t]); return; }
        Queue.PlayNext(t); PreloadNext();
    }

    /// <summary>Quita de la cola; si era la que suena, pasa a la siguiente (o se detiene si no queda nada).</summary>
    public void RemoveAt(int orderPos)
    {
        var wasPlaying = IsPlaying;
        if (!Queue.RemoveAt(orderPos)) { PreloadNext(); return; }
        if (Queue.Current is null) { SetPlaying(false); TrackChanged?.Invoke(null); return; }
        if (OpenCurrent()) SetPlaying(wasPlaying);
    }

    public void Move(int from, int to) { if (Queue.Move(from, to)) PreloadNext(); }

    public void ClearQueue() { Queue.KeepCurrentOnly(); PreloadNext(); }

    public void Tick()
    {
        if (engine.Now is not { } now) return;
        if (now.Serial != _curSerial)
        {
            if (now.Serial != _nextSerial) return;   // serial viejo: lo ignoramos
            _curSerial = _nextSerial;
            if (Queue.AdvanceAuto()) { _counted = false; TrackChanged?.Invoke(Queue.Current); PreloadNext(); }
        }
        if (!_counted && Queue.Current is { } t && now.Position >= TimeSpan.FromMilliseconds(Math.Min(30_000, Math.Max(1000, t.PlayDurationMs / 2))))
        {
            _counted = true;
            recordPlay?.Invoke(t.Id);
        }
        if (engine.State == PlayerState.Ended && IsPlaying && !_endHandled)
        {
            _endHandled = true;
            // Gapless no disponible (p. ej. falló la precarga) o fin de cola.
            if (Queue.AdvanceAuto() && OpenCurrent()) SetPlaying(true);
            else SetPlaying(false);
        }
    }

    private bool GoCurrent()
    {
        if (!OpenCurrent()) return false;
        SetPlaying(true);   // tocar "siguiente" siempre reproduce
        return true;
    }

    // Abre la pista actual; si falla pasa a la siguiente hasta agotar la cola.
    private bool OpenCurrent()
    {
        for (var tries = Queue.Count; tries > 0 && Queue.Current is { } t; tries--)
        {
            try
            {
                _curSerial = engine.Open(t.Path, Start(t), t.CueEndMs is { } e ? TimeSpan.FromMilliseconds(e) : null, Rg(t));
                _counted = false; _endHandled = false;
                TrackChanged?.Invoke(t);
                PreloadNext();
                return true;
            }
            catch (PowerBayException ex)
            {
                TrackFailed?.Invoke(t, ex.Message);
                if (!Queue.MoveNext()) break;
            }
        }
        SetPlaying(false);
        TrackChanged?.Invoke(null);
        return false;
    }

    private void PreloadNext()
    {
        _nextSerial = 0;
        if (Queue.PeekNext() is not { } n) { engine.ClearNext(); return; }
        try { _nextSerial = engine.SetNext(n.Path, Start(n), n.CueEndMs is { } e ? TimeSpan.FromMilliseconds(e) : null, Rg(n)); }
        catch (PowerBayException) { engine.ClearNext(); }   // Tick lo resuelve al terminar la actual
    }

    private static ReplayGainTags? Rg(TrackRow t) => ReplayGainTags.From(t.RgTrackGainDb, t.RgTrackPeak, t.RgAlbumGainDb, t.RgAlbumPeak);

    private static TimeSpan? Start(TrackRow t) => t.CueStartMs > 0 ? TimeSpan.FromMilliseconds(t.CueStartMs) : null;

    private void SetPlaying(bool v)
    {
        if (v) engine.Play(); else engine.Pause();
        if (IsPlaying == v) return;
        IsPlaying = v;
        StateChanged?.Invoke();
    }
}
