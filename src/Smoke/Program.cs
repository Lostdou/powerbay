using PowerBay.Interop;

// Uso: Smoke                     -> verifica el puente (versión, bits)
//      Smoke <archivo> [--test]  -> reproduce; con --test hace una prueba automática (volumen bajo, ~5 s)
Console.WriteLine($"powerbaycore abi={Player.AbiVersion} version={Player.CoreVersion} native_bits={Player.NativeBits} managed_bits={IntPtr.Size * 8}");
if (Player.NativeBits != IntPtr.Size * 8) return 1;
if (args.Length == 0) return 0;

using var p = new Player();
p.Open(args[0]);
if (p.Now is null) { Console.WriteLine("sin posición tras Open"); return 1; }
Console.WriteLine($"duración={p.Duration.TotalSeconds:F3} s");

if (args.Contains("--exclusive"))   // prueba breve y en silencio: toma el dispositivo ~1 s
{
    p.Volume = 0f; p.Play(); Thread.Sleep(200);
    var w = p.SetOutput(-1, true, true, true);
    Console.WriteLine($"exclusivo: {p.Output} aviso={w ?? "(ninguno)"} estado={p.State}");
    Thread.Sleep(800);
    p.SetOutput(-1, false, false, true);
    Console.WriteLine($"vuelta a compartido: {p.Output}");
    return 0;
}

if (args.Contains("--test"))
{
    int fail = 0;
    void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); if (!ok) fail++; }

    p.Volume = 0.15f;
    p.Play();
    Thread.Sleep(1500);
    var t1 = p.Position;
    Check(t1 > TimeSpan.FromMilliseconds(1000) && t1 < TimeSpan.FromMilliseconds(2000), $"avanza en reproducción (pos={t1.TotalMilliseconds:F0} ms tras 1500 ms)");

    p.Pause();
    Thread.Sleep(100);
    var tp = p.Position; Thread.Sleep(500);
    Check(Math.Abs((p.Position - tp).TotalMilliseconds) < 5, "en pausa no avanza");

    var target = p.Duration / 2;
    p.Seek(target);
    Thread.Sleep(300);                 // el seek es asíncrono (hilo de decode)
    var ts = p.Position;
    Check(Math.Abs((ts - target).TotalMilliseconds) < 50, $"seek a {target.TotalSeconds:F1}s cae en ±50 ms (pos={ts.TotalMilliseconds:F0})");

    p.Play();
    Thread.Sleep(1000);
    var t2 = p.Position - ts;
    Check(t2 > TimeSpan.FromMilliseconds(800) && t2 < TimeSpan.FromMilliseconds(1300), $"avanza tras seek (+{t2.TotalMilliseconds:F0} ms en 1000 ms)");

    p.Seek(p.Duration - TimeSpan.FromMilliseconds(600));
    Thread.Sleep(1800);
    Check(p.State == PlayerState.Ended, $"llega al final (estado={p.State})");
    // Puente DSP: respuesta del EQ y setters sobre un reproductor real
    var resp = Player.EqResponse(0, [new EqBand(BandType.Peak, 1000, 1f, 6f)], [1000f, 20f]);
    Check(Math.Abs(resp[0] - 6f) < 0.01f && Math.Abs(resp[1]) < 0.05f, $"EqResponse: 1 kHz = {resp[0]:F3} dB, 20 Hz = {resp[1]:F3} dB");
    try
    {
        p.SetEq(true, -3f, [new EqBand(BandType.LowShelf, 100, 0.707f, 4f), new EqBand(BandType.Peak, 3000, 1f, -2f)]);
        p.SetTone(true, 2f, -1f); p.SetLimiter(true, -0.5f); p.SetSpace(0.2f, 0.3f, false); p.SetReverb(true, ReverbSettings.Default); p.SetTempo(1.1f); p.SetReplayGain(ReplayGainMode.Track, 0f, -6f, true); p.SetCrossfade(3000);
        Check(true, "setters DSP aceptados por el core");
    }
    catch (PowerBayException ex) { Check(false, "setters DSP: " + ex.Message); }
    // Salida: lista de dispositivos, estado y reabrir en compartido (no toca exclusivo: no robar el dispositivo)
    try
    {
        var devs = p.Devices(); var st = p.Output;
        Check(devs.Count > 0 && st.SampleRate >= 8000 && st.Bits >= 16, $"salida: {devs.Count} dispositivo(s), {st.SampleRate} Hz / {st.Bits} bit");
        p.Open(args[0]); p.Seek(TimeSpan.FromSeconds(10)); p.Play(); Thread.Sleep(300);
        var b = p.Now!.Value; p.SetOutput(-1, false, false, true); Thread.Sleep(300); var a = p.Now!.Value;
        Check(a.Serial == b.Serial && p.State == PlayerState.Playing && a.Position > b.Position && a.Position - b.Position < TimeSpan.FromMilliseconds(1500),
            $"SetOutput en reproducción retoma ({b.Position.TotalMilliseconds:F0} -> {a.Position.TotalMilliseconds:F0} ms, mismo serial)");
        p.Pause();
        var warn = p.SetOutput(-1, false, false, true);
        Check(p.Output.SampleRate > 0 && p.State != PlayerState.Playing, $"SetOutput compartido OK (estado={p.State}, {p.Output}){(warn is null ? "" : " (" + warn + ")")}");
    }
    catch (PowerBayException ex) { Check(false, "salida: " + ex.Message); }
    Console.WriteLine(fail == 0 ? "M0 OK" : $"M0 FALLÓ ({fail})");
    return fail;
}

p.Play();
while (p.State is PlayerState.Playing or PlayerState.Paused)
{
    Console.Write($"\r{p.Position.TotalSeconds:F1} / {p.Duration.TotalSeconds:F1} s  ");
    Thread.Sleep(250);
}
Console.WriteLine();
return 0;
