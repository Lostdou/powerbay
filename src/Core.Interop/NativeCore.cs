using System.Runtime.InteropServices;

namespace Vibra.Interop;

/// <summary>P/Invoke al core C++ (vibracore.dll). Único punto de entrada nativo; espeja core/include/vibra.h.</summary>
internal static partial class NativeCore
{
    private const string Lib = "vibracore";

    [LibraryImport(Lib, EntryPoint = "vibra_abi_version")] internal static partial int AbiVersion();
    [LibraryImport(Lib, EntryPoint = "vibra_version")] internal static partial int Version();
    [LibraryImport(Lib, EntryPoint = "vibra_pointer_bits")] internal static partial int PointerBits();

    [LibraryImport(Lib, EntryPoint = "vibra_player_create")] internal static partial int PlayerCreate(out IntPtr player);
    [LibraryImport(Lib, EntryPoint = "vibra_player_destroy")] internal static partial void PlayerDestroy(IntPtr player);
    [LibraryImport(Lib, EntryPoint = "vibra_open", StringMarshalling = StringMarshalling.Utf8)] internal static partial int Open(IntPtr p, string path, long startMs, long endMs);
    [LibraryImport(Lib, EntryPoint = "vibra_set_next", StringMarshalling = StringMarshalling.Utf8)] internal static partial int SetNext(IntPtr p, string path, long startMs, long endMs);
    [LibraryImport(Lib, EntryPoint = "vibra_clear_next")] internal static partial void ClearNext(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "vibra_play")] internal static partial int Play(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "vibra_pause")] internal static partial int Pause(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "vibra_seek")] internal static partial int Seek(IntPtr p, long ms);
    [LibraryImport(Lib, EntryPoint = "vibra_set_volume")] internal static partial int SetVolume(IntPtr p, float gain);
    [LibraryImport(Lib, EntryPoint = "vibra_position")] internal static partial int Position(IntPtr p, out int serial, out long posMs, out long durMs);
    [LibraryImport(Lib, EntryPoint = "vibra_state")] internal static partial int State(IntPtr p);
    [LibraryImport(Lib, EntryPoint = "vibra_last_error")] internal static partial IntPtr LastError(IntPtr p);
}
