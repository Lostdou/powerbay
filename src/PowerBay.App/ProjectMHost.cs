using Avalonia.Controls;
using Avalonia.Platform;
using PowerBay.Interop;

namespace PowerBay.App;

/// <summary>Aloja la ventana hija nativa del visualizador projectM dentro de la UI de Avalonia.</summary>
public sealed class ProjectMHost : NativeControlHost
{
    public Player? Engine { get; set; }
    public string? PresetDir { get; set; }
    public VizHandle? Viz { get; private set; }
    public string? Error { get; private set; }
    public event Action<VizHandle?>? VizChanged;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (Engine is null) return base.CreateNativeControlCore(parent);
        try
        {
            Viz = Engine.CreateViz(parent.Handle, Math.Max(16, (int)Bounds.Width), Math.Max(16, (int)Bounds.Height), PresetDir);
            VizChanged?.Invoke(Viz);
            return new PlatformHandle(Viz.Hwnd, "HWND");
        }
        catch (PowerBayException ex)
        {
            Error = ex.Message;
            VizChanged?.Invoke(null);
            return base.CreateNativeControlCore(parent);
        }
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (Viz is { } v) { Viz = null; v.Dispose(); VizChanged?.Invoke(null); }   // destruye también la ventana
        else base.DestroyNativeControlCore(control);
    }
}
