namespace PowerBay.Interop;

public enum BandType { Peak = 0, LowShelf = 1, HighShelf = 2 }
public enum ReplayGainMode { Off = 0, Track = 1, Album = 2 }

/// <summary>Una banda del ecualizador. Q es el factor de calidad (en shelves, la pendiente).</summary>
public readonly record struct EqBand(BandType Type, float Freq, float Q, float GainDb);

/// <summary>ReplayGain de una pista tal como está en sus etiquetas. NaN = sin dato.</summary>
public readonly record struct ReplayGainTags(float TrackGainDb, float TrackPeak, float AlbumGainDb, float AlbumPeak)
{
    public static ReplayGainTags? From(double? tg, double? tp, double? ag, double? ap) =>
        tg is null && ag is null ? null
            : new((float)(tg ?? double.NaN), (float)(tp ?? double.NaN), (float)(ag ?? double.NaN), (float)(ap ?? double.NaN));
}

/// <summary>Controles de sonido del core. Seguros desde cualquier hilo; se aplican en el siguiente bloque de audio.</summary>
public interface IDspEngine
{
    int MaxBands { get; }
    void SetEq(bool enabled, float preampDb, IReadOnlyList<EqBand> bands);
    void SetTone(bool enabled, float bassDb, float trebleDb);
    void SetLimiter(bool enabled, float ceilingDb);
    void SetReplayGain(ReplayGainMode mode, float preampDb, float fallbackDb, bool preventClip);
    void SetCrossfade(int ms);
}

public readonly record struct OutputState(int SampleRate, int Bits, bool Exclusive);

/// <summary>Dispositivo de salida y modo (WASAPI compartido/exclusivo). Cambiar la salida reabre la pista actual en la misma posición.</summary>
public interface IOutputEngine
{
    IReadOnlyList<string> Devices();
    /// <param name="device">Índice en <see cref="Devices"/>; -1 = predeterminado de Windows.</param>
    /// <returns>Aviso si hubo que degradar (p. ej. el dispositivo no admitió exclusivo); null si todo OK.</returns>
    string? SetOutput(int device, bool exclusive, bool followFileRate, bool dither);
    OutputState Output { get; }
}

/// <summary>Datos de lo que suena para visualizaciones. Seguro desde cualquier hilo.</summary>
public interface IVisualEngine
{
    /// <summary>Rellena <paramref name="db"/> con bandas log 20 Hz..20 kHz en dBFS (-100..0).</summary>
    void Spectrum(Span<float> db);
    /// <summary>Copia los últimos <c>stereo.Length / 2</c> frames (máx. 4096) estéreo intercalados; devuelve los reales.</summary>
    int Tap(Span<float> stereo);
}
