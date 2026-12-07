using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Vibra.Interop;

namespace Vibra.App;

/// <summary>Espectro en vivo (~30 fps, solo mientras la pantalla está visible). Sube rápido, cae suave; el pico cae más despacio.</summary>
public sealed partial class VisualizerViewModel : ObservableObject
{
    private const int Bands = 64;
    private const float FloorDb = -80f;
    private readonly IVisualEngine? _eng;
    private readonly DispatcherTimer _timer;
    private readonly float[] _db = new float[Bands];
    private readonly double[] _lv = new double[Bands], _pk = new double[Bands];

    [ObservableProperty] private IReadOnlyList<double>? _levels;
    [ObservableProperty] private IReadOnlyList<double>? _peaks;

    public bool Available => _eng is not null;

    public VisualizerViewModel(IVisualEngine? engine)
    {
        _eng = engine;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Step());
    }

    public void Run(bool on) { if (on && _eng is not null) _timer.Start(); else _timer.Stop(); }

    private void Step()
    {
        try { _eng!.Spectrum(_db); } catch { return; }
        for (var i = 0; i < Bands; i++)
        {
            var v = Math.Clamp((_db[i] - FloorDb) / -FloorDb, 0, 1);   // -80 dBFS -> 0, 0 dBFS -> 1
            _lv[i] = v > _lv[i] ? v : _lv[i] * 0.82 + v * 0.18;
            _pk[i] = _lv[i] > _pk[i] ? _lv[i] : Math.Max(_lv[i], _pk[i] - 0.012);
        }
        Levels = [.. _lv]; Peaks = [.. _pk];
    }
}
