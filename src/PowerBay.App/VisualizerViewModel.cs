using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerBay.Interop;

namespace PowerBay.App;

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

    [ObservableProperty] private bool _useProjectM;
    [ObservableProperty] private string _vizInfo = "";
    [ObservableProperty] private bool _autoChange = true;
    private VizHandle? _viz;
    private int _tick;

    public bool Available => _eng is not null;

    public void SetViz(VizHandle? v, string? error)
    {
        _viz = v;
        VizInfo = v is null ? (error ?? "") : v.PresetCount == 0 ? Loc.T("Sin presets: copiá archivos .milk a la carpeta presets") : "";
        if (v is not null) ApplyOptions();
    }

    partial void OnAutoChangeChanged(bool value) => ApplyOptions();
    private void ApplyOptions() => _viz?.SetOptions(AutoChange ? 20 : 0, true);
    [RelayCommand] private void NextPreset() => _viz?.Next(true);
    [RelayCommand] private void PreviousPreset() => _viz?.Previous(true);

    public VisualizerViewModel(IVisualEngine? engine)
    {
        _eng = engine;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Step());
    }

    public void Run(bool on) { if (on && _eng is not null) _timer.Start(); else _timer.Stop(); }

    private void Step()
    {
        if (UseProjectM)
        {
            if (_viz is not null && _viz.PresetCount > 0 && ++_tick % 10 == 0) VizInfo = _viz.PresetName;
            return;
        }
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
