using System.Runtime.InteropServices;

namespace Vibra.Interop;

public enum PlayerState { Idle = 0, Playing = 1, Paused = 2, Ended = 3 }

public sealed class VibraException(string message, int code) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Pista que suena ahora: el serial lo entregan Open/SetNext.</summary>
public readonly record struct PlaybackPosition(int Serial, TimeSpan Position, TimeSpan Duration);

/// <summary>Reproductor sobre el core nativo. Un hilo cualquiera puede llamar; el audio corre en el core.</summary>
public sealed class Player : IAudioEngine, IDisposable
{
    private IntPtr _h;

    public Player()
    {
        var rc = NativeCore.PlayerCreate(out _h);
        if (rc != 0) throw new VibraException("No se pudo crear el reproductor (dispositivo de salida)", rc);
    }

    public static int AbiVersion => NativeCore.AbiVersion();
    public static int NativeBits => NativeCore.PointerBits();
    public static Version CoreVersion { get { var v = NativeCore.Version(); return new(v / 10000, v / 100 % 100, v % 100); } }

    /// <summary>Abre una pista (o un tramo CUE [start, end) de un archivo) y devuelve su serial.</summary>
    public int Open(string path, TimeSpan? start = null, TimeSpan? end = null) =>
        CheckSerial(NativeCore.Open(H, path, Ms(start, 0), Ms(end, -1)), "abrir");
    /// <summary>Encadena la siguiente pista sin hueco. Devuelve su serial.</summary>
    public int SetNext(string path, TimeSpan? start = null, TimeSpan? end = null) =>
        CheckSerial(NativeCore.SetNext(H, path, Ms(start, 0), Ms(end, -1)), "precargar");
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
        throw new VibraException($"Error al {what}: {err} (código {rc})", rc);
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _h, IntPtr.Zero);
        if (h != IntPtr.Zero) NativeCore.PlayerDestroy(h);
    }
}
