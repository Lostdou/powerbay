using System.Runtime.InteropServices;

namespace Vibra.Interop;

public enum PlayerState { Idle = 0, Playing = 1, Paused = 2, Ended = 3 }

public sealed class VibraException(string message, int code) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Reproductor sobre el core nativo. Un hilo cualquiera puede llamar; el audio corre en el core.</summary>
public sealed class Player : IDisposable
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

    public void Open(string path) => Check(NativeCore.Open(H, path), "abrir");
    public void Play() => Check(NativeCore.Play(H), "reproducir");
    public void Pause() => Check(NativeCore.Pause(H), "pausar");
    public void Seek(TimeSpan to) => Check(NativeCore.Seek(H, (long)to.TotalMilliseconds), "seek");
    public float Volume { set => Check(NativeCore.SetVolume(H, value), "volumen"); }
    public TimeSpan Position => TimeSpan.FromMilliseconds(NativeCore.PositionMs(H));
    public TimeSpan Duration => TimeSpan.FromMilliseconds(NativeCore.DurationMs(H));
    public PlayerState State => (PlayerState)NativeCore.State(H);

    private IntPtr H => _h != IntPtr.Zero ? _h : throw new ObjectDisposedException(nameof(Player));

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
