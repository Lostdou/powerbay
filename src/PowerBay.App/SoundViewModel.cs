using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerBay.Interop;
using PowerBay.Library;

namespace PowerBay.App;

public sealed partial class BandVm(SoundViewModel owner, string label) : ObservableObject
{
    public string Label { get; } = label;
    [ObservableProperty] private double _gain;
    partial void OnGainChanged(double value) => owner.OnGraphicEdited();
}

public sealed record PresetItem(EqPreset Preset)
{
    public string Name => Preset.Source == "builtin" ? Preset.Name : $"{Preset.Name}  ·  {(Preset.Source == "autoeq" ? "AutoEq" : "mío")}";
}

/// <summary>Estado de la pantalla "Sonido": EQ, tono, limitador, ReplayGain y crossfade. Aplica al core y lo guarda en settings.</summary>
public sealed partial class SoundViewModel : ObservableObject
{
    private const double CurveW = 560, CurveH = 170, CurveRange = 15;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IDspEngine? _dsp;
    private readonly IOutputEngine? _out;
    private readonly SettingsStore _s;
    private readonly EqPresetStore _store;
    private readonly AutoEqCatalog _catalog = new(Path.Combine(AppContext.BaseDirectory, "autoeq", "autoeq.db"));
    private readonly DispatcherTimer _saveTimer;
    private bool _loading;
    private List<EqBandSpec> _bands = [];
    private string _kind = "graphic";

    public ObservableCollection<BandVm> Graphic { get; } = [];
    public ObservableCollection<PresetItem> Presets { get; } = [];
    public IReadOnlyList<string> RgModes { get; } = ["Desactivado", "Por pista", "Por álbum"];

    [ObservableProperty] private bool _eqEnabled;
    [ObservableProperty] private double _preamp;
    [ObservableProperty] private PresetItem? _selected;
    [ObservableProperty] private string _presetName = "";
    [ObservableProperty] private string _parametricText = "";
    [ObservableProperty] private bool _isGraphic = true;
    [ObservableProperty] private IList<Point> _curve = [];
    [ObservableProperty] private string _message = "";

    [ObservableProperty] private bool _toneEnabled;
    [ObservableProperty] private double _bass, _treble;
    [ObservableProperty] private bool _limiterEnabled = true;
    [ObservableProperty] private double _ceiling = -0.3;
    [ObservableProperty] private int _rgMode;
    [ObservableProperty] private double _rgPreamp, _rgFallback = -6;
    [ObservableProperty] private bool _preventClip = true;
    [ObservableProperty] private double _crossfadeSec;

    // Salida
    public ObservableCollection<string> Devices { get; } = [];
    [ObservableProperty] private int _deviceIndex;   // 0 = predeterminado de Windows; n = dispositivo n-1
    [ObservableProperty] private bool _exclusive, _followRate, _dither = true;
    [ObservableProperty] private string _outputInfo = "", _outputMessage = "";
    public bool HasOutput => _out is not null;

    public bool CanDelete => Selected is { Preset.Source: not "builtin" };

    public SoundViewModel(IDspEngine? dsp, IOutputEngine? output, SettingsStore settings, EqPresetStore store)
    {
        _dsp = dsp; _out = output; _s = settings; _store = store;
        CatalogSize = _catalog.Count();
        foreach (var f in EqBuiltins.GraphicFreqs) Graphic.Add(new BandVm(this, f >= 1000 ? $"{f / 1000:0.#}k" : $"{f:0}"));
        _saveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => { _saveTimer.Stop(); Persist(); });
        ReloadPresets();
        Load();
    }

    // ---- presets ----
    // ---- buscador AutoEq ----
    public int CatalogSize { get; }
    public ObservableCollection<AutoEqEntry> Results { get; } = [];
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private AutoEqEntry? _selectedResult;
    [ObservableProperty] private string _searchInfo = "";
    public bool CatalogAvailable => _catalog.Available;

    partial void OnSearchTextChanged(string value)
    {
        Results.Clear();
        var q = value.Trim();
        if (q.Length == 0) { SearchInfo = ""; return; }
        var found = _catalog.Search(q);
        foreach (var e in found) Results.Add(e);
        SearchInfo = found.Count == 0 ? "Sin resultados." : found.Count == 60 ? "Mostrando los primeros 60; afiná la búsqueda." : $"{found.Count} resultado(s).";
    }

    partial void OnSelectedResultChanged(AutoEqEntry? value)
    {
        if (value is null) return;
        var p = value.ToPreset();
        ApplyPreset(p);
        _loading = true; Selected = null; _loading = false;
        OnPropertyChanged(nameof(CanDelete));
        PresetName = p.Name;   // listo para "Guardar preset"
        EqEnabled = true;
        Message = $"Aplicado «{p.Name}» ({value.Source}). Guardalo con un nombre si querés conservarlo.";
    }

    private void ReloadPresets(string? select = null)
    {
        var keep = select ?? Selected?.Preset.Name;
        Presets.Clear();
        foreach (var p in EqBuiltins.All) Presets.Add(new PresetItem(p));
        foreach (var p in _store.List()) Presets.Add(new PresetItem(p));
        _loading = true;
        Selected = Presets.FirstOrDefault(x => x.Preset.Name == keep) ?? Presets[0];
        _loading = false;
        OnPropertyChanged(nameof(CanDelete));
    }

    partial void OnSelectedChanged(PresetItem? value)
    {
        OnPropertyChanged(nameof(CanDelete));
        if (_loading || value is null) return;
        ApplyPreset(value.Preset);
        PresetName = value.Preset.Source == "user" ? value.Preset.Name : "";
    }

    private void ApplyPreset(EqPreset p)
    {
        _loading = true;
        _bands = p.Bands.ToList();
        _kind = p.Kind;
        Preamp = p.PreampDb;
        IsGraphic = p.Kind == "graphic" && p.Bands.Count == Graphic.Count;
        if (IsGraphic) for (var i = 0; i < Graphic.Count; i++) Graphic[i].Gain = p.Bands[i].Gain;
        ParametricText = IsGraphic ? "" : DescribeBands(_bands);
        _loading = false;
        Changed();
    }

    private static string DescribeBands(IEnumerable<EqBandSpec> bands)
    {
        var sb = new StringBuilder();
        var i = 1;
        foreach (var b in bands)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{i++,2}.  {(b.Type switch { "lowshelf" => "Shelf grave", "highshelf" => "Shelf agudo", _ => "Pico" }),-12} {b.Freq,7:0} Hz   {b.Gain,+6:0.0;-0.0} dB   Q {b.Q:0.00}"));
        return sb.ToString().TrimEnd();
    }

    public void OnGraphicEdited()
    {
        if (_loading) return;
        _kind = "graphic"; IsGraphic = true; ParametricText = "";
        _bands = Graphic.Select((g, i) => new EqBandSpec("peak", EqBuiltins.GraphicFreqs[i], EqBuiltins.GraphicQ, Math.Round(g.Gain, 1))).ToList();
        Changed();
    }

    [RelayCommand]
    private void SavePreset()
    {
        var name = PresetName.Trim();
        if (name.Length == 0) { Message = "Escribí un nombre para el preset."; return; }
        if (EqBuiltins.All.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { Message = "Ese nombre es de un preset incluido; usá otro."; return; }
        _store.Save(new EqPreset(0, name, "user", _kind, Preamp, _bands));
        ReloadPresets(name); Message = $"Guardado «{name}».";
    }

    [RelayCommand]
    private void DeletePreset()
    {
        if (Selected is not { Preset: { Source: not "builtin" } p }) return;
        _store.Delete(p.Id);
        ReloadPresets("Plano"); ApplyPreset(Selected!.Preset); Message = $"Eliminado «{p.Name}».";
    }

    public void ImportAutoEq(string path)
    {
        try
        {
            var p = AutoEq.Parse(Path.GetFileNameWithoutExtension(path).Replace(" ParametricEQ", ""), File.ReadAllText(path));
            if (p is null) { Message = "El archivo no tiene filtros reconocibles (se espera un ParametricEQ.txt de AutoEq)."; return; }
            _store.Save(p);
            ReloadPresets(p.Name); ApplyPreset(Selected!.Preset);
            Message = $"Importado «{p.Name}» con {p.Bands.Count} filtros.";
        }
        catch (Exception ex) { Message = "No se pudo importar: " + ex.Message; }
    }

    // ---- cambios de parámetros ----
    partial void OnEqEnabledChanged(bool value) => Changed();
    partial void OnPreampChanged(double value) => Changed();
    partial void OnToneEnabledChanged(bool value) => ApplyTone();
    partial void OnBassChanged(double value) => ApplyTone();
    partial void OnTrebleChanged(double value) => ApplyTone();
    partial void OnLimiterEnabledChanged(bool value) => ApplyLimiter();
    partial void OnCeilingChanged(double value) => ApplyLimiter();
    partial void OnRgModeChanged(int value) => ApplyRg();
    partial void OnRgPreampChanged(double value) => ApplyRg();
    partial void OnRgFallbackChanged(double value) => ApplyRg();
    partial void OnPreventClipChanged(bool value) => ApplyRg();
    partial void OnDeviceIndexChanged(int value) => ApplyOutput();
    partial void OnExclusiveChanged(bool value) => ApplyOutput();
    partial void OnFollowRateChanged(bool value) => ApplyOutput();
    partial void OnDitherChanged(bool value) => ApplyOutput();
    partial void OnCrossfadeSecChanged(double value) { if (!_loading) { _dsp?.SetCrossfade((int)(value * 1000)); Dirty(); } }

    private void Changed()
    {
        if (_loading) return;
        ApplyEq();
        RedrawCurve();
        Dirty();
    }

    private void ApplyEq() => _dsp?.SetEq(EqEnabled, (float)Preamp, ToBands());
    private void ApplyTone() { if (_loading) return; _dsp?.SetTone(ToneEnabled, (float)Bass, (float)Treble); Dirty(); }
    private void ApplyLimiter() { if (_loading) return; _dsp?.SetLimiter(LimiterEnabled, (float)Ceiling); Dirty(); }
    private void ApplyRg() { if (_loading) return; _dsp?.SetReplayGain((ReplayGainMode)RgMode, (float)RgPreamp, (float)RgFallback, PreventClip); Dirty(); }
    private void ApplyOutput()
    {
        if (_loading || _out is null || DeviceIndex < 0) return;
        try { OutputMessage = _out.SetOutput(DeviceIndex - 1, Exclusive, FollowRate, Dither) ?? ""; }
        catch (PowerBayException ex) { OutputMessage = ex.Message; }
        RefreshOutput();
        Dirty();
    }

    /// <summary>Muestra la tasa y profundidad con que está abierto el dispositivo (la tasa cambia sola con "seguir archivo").</summary>
    public void RefreshOutput()
    {
        if (_out is null) return;
        var s = _out.Output;
        OutputInfo = s.SampleRate > 0 ? $"{s.SampleRate / 1000.0:0.###} kHz · {(s.Bits == 32 && !s.Exclusive ? "32 bit float" : $"{s.Bits} bit")} · {(s.Exclusive ? "WASAPI exclusivo" : "WASAPI compartido")}" : "";
    }

    private void LoadOutput()
    {
        if (_out is null) return;
        _loading = true;
        Devices.Clear(); Devices.Add("Predeterminado de Windows");
        foreach (var d in _out.Devices()) Devices.Add(d);
        var saved = _s.Get("out.device");
        DeviceIndex = saved is null ? 0 : Math.Max(0, Devices.IndexOf(saved));
        Exclusive = _s.GetBool("out.exclusive", false); FollowRate = _s.GetBool("out.follow", false); Dither = _s.GetBool("out.dither", true);
        _loading = false;
        if (Exclusive || FollowRate || DeviceIndex > 0 || !Dither) ApplyOutput(); else RefreshOutput();
    }

    private void Dirty() { _saveTimer.Stop(); _saveTimer.Start(); }

    private List<EqBand> ToBands() => _bands.Select(b => new EqBand(b.Type switch { "lowshelf" => BandType.LowShelf, "highshelf" => BandType.HighShelf, _ => BandType.Peak },
        (float)b.Freq, (float)b.Q, (float)b.Gain)).ToList();

    private void RedrawCurve()
    {
        const int N = 160;
        var f = new float[N];
        for (var i = 0; i < N; i++) f[i] = (float)(20 * Math.Pow(1000, i / (double)(N - 1)));   // 20 Hz .. 20 kHz, logarítmico
        float[] db;
        try { db = Player.EqResponse((float)Preamp, ToBands(), f); }
        catch { return; }
        var pts = new List<Point>(N);
        for (var i = 0; i < N; i++)
            pts.Add(new Point(i / (double)(N - 1) * CurveW, CurveH / 2 - Math.Clamp(db[i], -CurveRange, CurveRange) / CurveRange * (CurveH / 2)));
        Curve = pts;
    }

    // ---- persistencia ----
    private void Load()
    {
        _loading = true;
        EqEnabled = _s.GetBool("eq.enabled", false);
        var name = _s.Get("eq.preset");
        var saved = _s.Get("eq.bands");
        ToneEnabled = _s.GetBool("tone.enabled", false); Bass = _s.GetDouble("tone.bass", 0); Treble = _s.GetDouble("tone.treble", 0);
        LimiterEnabled = _s.GetBool("limiter.enabled", true); Ceiling = _s.GetDouble("limiter.ceiling", -0.3);
        RgMode = (int)_s.GetDouble("rg.mode", 0); RgPreamp = _s.GetDouble("rg.preamp", 0); RgFallback = _s.GetDouble("rg.fallback", -6);
        PreventClip = _s.GetBool("rg.clip", true);
        CrossfadeSec = _s.GetDouble("xfade.sec", 0);
        _loading = false;

        if (saved is not null)
        {
            try
            {
                _bands = JsonSerializer.Deserialize<List<EqBandSpec>>(saved, Json) ?? [];
                _kind = _s.Get("eq.kind") ?? "graphic";
                _loading = true;
                Preamp = _s.GetDouble("eq.preamp", 0);
                IsGraphic = _kind == "graphic" && _bands.Count == Graphic.Count;
                if (IsGraphic) for (var i = 0; i < Graphic.Count; i++) Graphic[i].Gain = _bands[i].Gain;
                ParametricText = IsGraphic ? "" : DescribeBands(_bands);
                _loading = true;
                Selected = Presets.FirstOrDefault(x => x.Preset.Name == name);
                _loading = false;
            }
            catch { ApplyPreset(EqBuiltins.All[0]); }
        }
        else ApplyPreset(EqBuiltins.All[0]);
        _loading = false;
        ApplyEq(); ApplyTone(); ApplyLimiter(); ApplyRg();
        _dsp?.SetCrossfade((int)(CrossfadeSec * 1000));
        LoadOutput();
        RedrawCurve();
        _saveTimer.Stop();
    }

    public void Persist()
    {
        try
        {
            _s.SetBool("eq.enabled", EqEnabled); _s.SetDouble("eq.preamp", Preamp); _s.Set("eq.kind", _kind);
            _s.Set("eq.bands", JsonSerializer.Serialize(_bands, Json)); _s.Set("eq.preset", Selected?.Preset.Name ?? "");
            _s.SetBool("tone.enabled", ToneEnabled); _s.SetDouble("tone.bass", Bass); _s.SetDouble("tone.treble", Treble);
            _s.SetBool("limiter.enabled", LimiterEnabled); _s.SetDouble("limiter.ceiling", Ceiling);
            _s.SetDouble("rg.mode", RgMode); _s.SetDouble("rg.preamp", RgPreamp); _s.SetDouble("rg.fallback", RgFallback); _s.SetBool("rg.clip", PreventClip);
            _s.SetDouble("xfade.sec", CrossfadeSec);
            _s.Set("out.device", DeviceIndex > 0 && DeviceIndex < Devices.Count ? Devices[DeviceIndex] : "");
            _s.SetBool("out.exclusive", Exclusive); _s.SetBool("out.follow", FollowRate); _s.SetBool("out.dither", Dither);
        }
        catch { /* no bloquea la UI por un fallo al guardar */ }
    }
}
