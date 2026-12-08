using System.Runtime.InteropServices;

namespace PowerBay.Interop;

/// <summary>P/Invoke al core C++ (powerbaycore.dll). Único punto de entrada nativo; espeja core/include/powerbay.h.</summary>
internal static partial class NativeCore
{
    private const string Lib = "powerbaycore";

    [LibraryImport(Lib, EntryPoint = "powerbay_abi_version")] internal static partial int AbiVersion();
    [LibraryImport(Lib, EntryPoint = "powerbay_version")] internal static partial int Version();
    [LibraryImport(Lib, EntryPoint = "powerbay_pointer_bits")] internal static partial int PointerBits();

    [LibraryImport(Lib, EntryPoint = "powerbay_player_create")] internal static partial int PlayerCreate(out IntPtr player);
    [LibraryImport(Lib, EntryPoint = "powerbay_player_destroy")] internal static partial void PlayerDestroy(IntPtr player);
    [LibraryImport(Lib, EntryPoint = "powerbay_open", StringMarshalling = StringMarshalling.Utf8)] internal static unsafe partial int Open(IntPtr p, string path, long startMs, long endMs, NativeRg* rg);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_next", StringMarshalling = StringMarshalling.Utf8)] internal static unsafe partial int SetNext(IntPtr p, string path, long startMs, long endMs, NativeRg* rg);
    [LibraryImport(Lib, EntryPoint = "powerbay_clear_next")] internal static partial void ClearNext(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "powerbay_play")] internal static partial int Play(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "powerbay_pause")] internal static partial int Pause(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "powerbay_seek")] internal static partial int Seek(IntPtr p, long ms);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_volume")] internal static partial int SetVolume(IntPtr p, float gain);
    [LibraryImport(Lib, EntryPoint = "powerbay_position")] internal static partial int Position(IntPtr p, out int serial, out long posMs, out long durMs);
    [LibraryImport(Lib, EntryPoint = "powerbay_state")] internal static partial int State(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_eq")] internal static partial int SetEq(IntPtr p, int enabled, float preampDb, ReadOnlySpan<NativeBand> bands, int n);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_tone")] internal static partial int SetTone(IntPtr p, int enabled, float bassDb, float trebleDb);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_limiter")] internal static partial int SetLimiter(IntPtr p, int enabled, float ceilingDb);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_space")] internal static partial int SetSpace(IntPtr p, float balance, float expand, int mono);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_reverb")] internal static partial int SetReverb(IntPtr p, int enabled, in ReverbSettings r);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_http_headers", StringMarshalling = StringMarshalling.Utf8)] internal static partial void SetHttpHeaders(string? headers);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_tempo")] internal static partial int SetTempo(IntPtr p, float ratio);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_replaygain")] internal static partial int SetReplayGain(IntPtr p, int mode, float preampDb, float fallbackDb, int preventClip);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_crossfade")] internal static partial int SetCrossfade(IntPtr p, int ms);
    [LibraryImport(Lib, EntryPoint = "powerbay_eq_response")] internal static partial int EqResponse(float preampDb, ReadOnlySpan<NativeBand> bands, int n, int sampleRate, ReadOnlySpan<float> freqs, int count, Span<float> outDb);
    [LibraryImport(Lib, EntryPoint = "powerbay_output_count")] internal static partial int OutputCount(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "powerbay_output_name")] internal static unsafe partial int OutputName(IntPtr p, int index, byte* buf, int cap);
    [LibraryImport(Lib, EntryPoint = "powerbay_set_output")] internal static partial int SetOutput(IntPtr p, int index, int exclusive, int followRate, int dither);
    [LibraryImport(Lib, EntryPoint = "powerbay_output_state")] internal static partial int OutputState(IntPtr p, out int rate, out int bits, out int exclusive);
    [LibraryImport(Lib, EntryPoint = "powerbay_pcm_tap")] internal static partial int PcmTap(IntPtr p, Span<float> stereo, int frames);
    [LibraryImport(Lib, EntryPoint = "powerbay_spectrum")] internal static partial int Spectrum(IntPtr p, Span<float> db, int bands);
    [LibraryImport(Lib, EntryPoint = "powerbay_viz_create", StringMarshalling = StringMarshalling.Utf8)] internal static partial int VizCreate(IntPtr p, IntPtr parentHwnd, int w, int h, string? presetDir, out IntPtr viz);
    [LibraryImport(Lib, EntryPoint = "powerbay_viz_destroy")] internal static partial void VizDestroy(IntPtr viz);
    [LibraryImport(Lib, EntryPoint = "powerbay_viz_hwnd")] internal static partial IntPtr VizHwnd(IntPtr viz);
    [LibraryImport(Lib, EntryPoint = "powerbay_viz_step")] internal static partial int VizStep(IntPtr viz, int dir, int hardCut);
    [LibraryImport(Lib, EntryPoint = "powerbay_viz_set_options")] internal static partial int VizSetOptions(IntPtr viz, int autoChangeS, int shuffle);
    [LibraryImport(Lib, EntryPoint = "powerbay_viz_preset_name")] internal static unsafe partial int VizPresetName(IntPtr viz, byte* buf, int cap);
    [LibraryImport(Lib, EntryPoint = "powerbay_viz_preset_count")] internal static partial int VizPresetCount(IntPtr viz);
    [LibraryImport(Lib, EntryPoint = "powerbay_waveform", StringMarshalling = StringMarshalling.Utf8)] internal static partial int Waveform(string path, long startMs, long endMs, int buckets, Span<float> peaks);
    [LibraryImport(Lib, EntryPoint = "powerbay_last_error")] internal static partial IntPtr LastError(IntPtr p);

    [StructLayout(LayoutKind.Sequential)] internal struct NativeBand { public int Type; public float Freq, Q, GainDb; }
    [StructLayout(LayoutKind.Sequential)] internal struct NativeRg { public float TrackGainDb, TrackPeak, AlbumGainDb, AlbumPeak; }
}
