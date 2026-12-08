using System.Runtime.InteropServices;

namespace PowerBay.Interop;

public enum PlayerState { Idle = 0, Playing = 1, Paused = 2, Ended = 3 }

public sealed class PowerBayException(string message, int code) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Pista que suena ahora: el serial lo entregan Open/SetNext.</summary>
public readonly record struct PlaybackPosition(int Serial, TimeSpan Position, TimeSpan Duration);

/// <summary>Reproductor sobre el core nativo. Un hilo cualquiera puede llamar; el audio corre en el core.</summary>
public sealed unsafe class Player : IAudioEngine, IDspEngine, IOutputEngine, IVisualEngine, IDisposable
{
    private IntPtr _h;

    public Player()
    {
        var rc = NativeCore.PlayerCreate(out _h);
        if (rc != 0) throw new PowerBayException("No se pudo crear el reproductor (dispositivo de salida)", rc);
    }

    public static int AbiVersion => NativeCore.AbiVersion();
    /// <summary>Cabeceras HTTP (una por línea "Nombre: valor") para abrir URLs remotas; null = las de FFmpeg. Global del proceso.</summary>
    void IAudioEngine.SetHttpHeaders(string? headers) => SetHttpHeaders(headers);
    public static void SetHttpHeaders(string? headers) => NativeCore.SetHttpHeaders(string.IsNullOrWhiteSpace(headers) ? null : string.Join("\r\n", headers.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) + "\r\n");
    public static int NativeBits => NativeCore.PointerBits();
    public static Version CoreVersion { get { var v = NativeCore.Version(); return new(v / 10000, v / 100 % 100, v % 100); } }

    /// <summary>Abre una pista (o un tramo CUE [start, end) de un archivo) y devuelve su serial.</summary>
    public int Open(string path, TimeSpan? start = null, TimeSpan? end = null, ReplayGainTags? rg = null)
    {
        var n = ToNative(rg);
        return CheckSerial(NativeCore.Open(H, path, Ms(start, 0), Ms(end, -1), rg is null ? null : &n), "abrir");
    }
    /// <summary>Encadena la siguiente pista sin hueco. Devuelve su serial.</summary>
    public int SetNext(string path, TimeSpan? start = null, TimeSpan? end = null, ReplayGainTags? rg = null)
    {
        var n = ToNative(rg);
        return CheckSerial(NativeCore.SetNext(H, path, Ms(start, 0), Ms(end, -1), rg is null ? null : &n), "precargar");
    }
    public void ClearNext() => NativeCore.ClearNext(H);
    public void Play() => Check(NativeCore.Play(H), "reproducir");
    public void Pause() => Check(NativeCore.Pause(H), "pausar");
    public void Seek(TimeSpan to) => Check(NativeCore.Seek(H, (long)to.TotalMilliseconds), "seek");
    public float Volume { set => Check(NativeCore.SetVolume(H, value), "volumen"); }
    public PlaybackPosition? Now =>
        NativeCore.Position(H, out var s, out var p, out var d) == 0
            ? new PlaybackPosition(s, TimeSpan.FromMilliseconds(p), TimeSpan.FromMilliseconds(d)) : null;
    public TimeSpan Position => Now?.Position ?? TimeSpan.Zero;
    public TimeSpan Duration => Now?.Duration ?? TimeSpan.Zero;
    public PlayerState State => (PlayerState)NativeCore.State(H);

    private IntPtr H => _h != IntPtr.Zero ? _h : throw new ObjectDisposedException(nameof(Player));

    private static NativeCore.NativeRg ToNative(ReplayGainTags? r) =>
        r is { } v ? new() { TrackGainDb = v.TrackGainDb, TrackPeak = v.TrackPeak, AlbumGainDb = v.AlbumGainDb, AlbumPeak = v.AlbumPeak } : default;

    // ---- DSP ----
    public int MaxBands => 32;

    public void SetEq(bool enabled, float preampDb, IReadOnlyList<EqBand> bands)
    {
        var n = Math.Min(bands.Count, MaxBands);
        var nb = new NativeCore.NativeBand[n];
        for (var i = 0; i < n; i++) nb[i] = new() { Type = (int)bands[i].Type, Freq = bands[i].Freq, Q = bands[i].Q, GainDb = bands[i].GainDb };
        Check(NativeCore.SetEq(H, enabled ? 1 : 0, preampDb, nb, n), "ecualizador");
    }
    public void SetTone(bool enabled, float bassDb, float trebleDb) => Check(NativeCore.SetTone(H, enabled ? 1 : 0, bassDb, trebleDb), "tono");
    public void SetLimiter(bool enabled, float ceilingDb) => Check(NativeCore.SetLimiter(H, enabled ? 1 : 0, ceilingDb), "limitador");
    public void SetSpace(float balance, float expand, bool mono) => Check(NativeCore.SetSpace(H, balance, expand, mono ? 1 : 0), "balance");
    public void SetReverb(bool enabled, ReverbSettings reverb) => Check(NativeCore.SetReverb(H, enabled ? 1 : 0, in reverb), "reverb");
    public void SetTempo(float ratio) => Check(NativeCore.SetTempo(H, ratio), "tempo");
    public void SetReplayGain(ReplayGainMode mode, float preampDb, float fallbackDb, bool preventClip) =>
        Check(NativeCore.SetReplayGain(H, (int)mode, preampDb, fallbackDb, preventClip ? 1 : 0), "ReplayGain");
    public void Spectrum(Span<float> db) { var rc = NativeCore.Spectrum(H, db, db.Length); if (rc < 0) Check(rc, "espectro"); }
    public int Tap(Span<float> stereo) { var n = NativeCore.PcmTap(H, stereo, stereo.Length / 2); return n < 0 ? 0 : n; }

    /// <summary>Crea el visualizador projectM como ventana hija de <paramref name="parentHwnd"/>. Llamar desde el hilo de UI.</summary>
    public VizHandle CreateViz(IntPtr parentHwnd, int width, int height, string? presetDir)
    {
        Check(NativeCore.VizCreate(H, parentHwnd, width, height, presetDir, out var v), "crear el visualizador");
        return new VizHandle(v);
    }

    /// <summary>Picos (0..1) de <paramref name="buckets"/> tramos iguales de la pista. Bloquea mientras decodifica: llamar desde un hilo de fondo.</summary>
    public static float[] Waveform(string path, int buckets, TimeSpan? start = null, TimeSpan? end = null)
    {
        var peaks = new float[buckets];
        var rc = NativeCore.Waveform(path, Ms(start, 0), Ms(end, -1), buckets, peaks);
        if (rc < 0) throw new PowerBayException($"Error al calcular la forma de onda (código {rc})", rc);
        return peaks;
    }

    public IReadOnlyList<string> Devices()
    {
        var n = NativeCore.OutputCount(H);
        var list = new List<string>(n);
        Span<byte> buf = stackalloc byte[512];
        for (var i = 0; i < n; i++)
        {
            fixed (byte* b = buf)
            {
                if (NativeCore.OutputName(H, i, b, buf.Length) != 0) continue;
                list.Add(Marshal.PtrToStringUTF8((IntPtr)b) ?? $"Dispositivo {i}");
            }
        }
        return list;
    }

    public string? SetOutput(int device, bool exclusive, bool followFileRate, bool dither)
    {
        var rc = NativeCore.SetOutput(H, device, exclusive ? 1 : 0, followFileRate ? 1 : 0, dither ? 1 : 0);
        var msg = Marshal.PtrToStringUTF8(NativeCore.LastError(H));
        if (rc != 0) throw new PowerBayException($"Error al cambiar la salida: {msg} (código {rc})", rc);
        return string.IsNullOrEmpty(msg) ? null : msg;
    }

    public OutputState Output
    {
        get { NativeCore.OutputState(H, out var r, out var b, out var x); return new(r, b, x != 0); }
    }

    public void SetCrossfade(int ms) => Check(NativeCore.SetCrossfade(H, ms), "crossfade");

    /// <summary>Respuesta en frecuencia (dB) de preamp + bandas, para dibujar la curva. No necesita dispositivo de audio.</summary>
    public static float[] EqResponse(float preampDb, IReadOnlyList<EqBand> bands, ReadOnlySpan<float> freqs, int sampleRate = 48000)
    {
        var n = Math.Min(bands.Count, 32);
        var nb = new NativeCore.NativeBand[n];
        for (var i = 0; i < n; i++) nb[i] = new() { Type = (int)bands[i].Type, Freq = bands[i].Freq, Q = bands[i].Q, GainDb = bands[i].GainDb };
        var res = new float[freqs.Length];
        var rc = NativeCore.EqResponse(preampDb, nb, n, sampleRate, freqs, freqs.Length, res);
        if (rc != 0) throw new PowerBayException("Error al calcular la respuesta del EQ", rc);
        return res;
    }

    private static long Ms(TimeSpan? t, long dflt) => t is { } v ? (long)v.TotalMilliseconds : dflt;

    private int CheckSerial(int rc, string what)
    {
        if (rc > 0) return rc;
        Check(rc, what);
        return rc;
    }

    private void Check(int rc, string what)
    {
        if (rc == 0) return;
        var err = Marshal.PtrToStringUTF8(NativeCore.LastError(H));
        throw new PowerBayException($"Error al {what}: {err} (código {rc})", rc);
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _h, IntPtr.Zero);
        if (h != IntPtr.Zero) NativeCore.PlayerDestroy(h);
    }
}

/// <summary>Visualizador projectM (ventana hija nativa con su propio hilo de render).</summary>
public sealed unsafe class VizHandle(IntPtr h) : IDisposable
{
    private IntPtr _h = h;
    public IntPtr Hwnd => NativeCore.VizHwnd(_h);
    public int PresetCount => NativeCore.VizPresetCount(_h);
    public void Next(bool hardCut = false) => NativeCore.VizStep(_h, 1, hardCut ? 1 : 0);
    public void Previous(bool hardCut = false) => NativeCore.VizStep(_h, -1, hardCut ? 1 : 0);
    public void SetOptions(int autoChangeSeconds, bool shuffle) => NativeCore.VizSetOptions(_h, autoChangeSeconds, shuffle ? 1 : 0);
    public string PresetName
    {
        get
        {
            Span<byte> buf = stackalloc byte[512];
            fixed (byte* b = buf) { if (NativeCore.VizPresetName(_h, b, buf.Length) != 0) return ""; return Marshal.PtrToStringUTF8((IntPtr)b) ?? ""; }
        }
    }
    public void Dispose() { var h = Interlocked.Exchange(ref _h, IntPtr.Zero); if (h != IntPtr.Zero) NativeCore.VizDestroy(h); }
}
