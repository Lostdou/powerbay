using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Vibra.App;

/// <summary>Temas y acentos: reemplaza los pinceles <c>Vibra*</c> de los recursos de la aplicación (la UI los usa con DynamicResource).</summary>
public static class ThemeService
{
    private sealed record Palette(bool Light, string Bg, string Panel, string Bar, string Border, string Raised, string Raised2, string Text2, string Text3, string Muted);

    private static readonly Dictionary<string, Palette> Themes = new()
    {
        ["Oscuro"] = new(false, "#0F1115", "#14171D", "#171B22", "#232833", "#1D222B", "#2A303C", "#9AA3B2", "#6B7280", "#8B93A1"),
        ["AMOLED"] = new(false, "#000000", "#0A0A0A", "#0D0D0D", "#1A1A1A", "#141414", "#232323", "#9AA3B2", "#6B7280", "#8B93A1"),
        ["Claro"] = new(true, "#F5F6F8", "#FFFFFF", "#EDEFF3", "#D9DDE5", "#E7EAF0", "#D3D8E2", "#4B5563", "#6B7280", "#5B6472"),
    };

    private static readonly Dictionary<string, string> Accents = new()
    {
        ["Violeta"] = "#7C5CFF", ["Océano"] = "#2D8CFF", ["Esmeralda"] = "#17A673", ["Ámbar"] = "#E08A00",
    };

    public static IReadOnlyList<string> ThemeNames { get; } = [.. Themes.Keys];
    public static IReadOnlyList<string> AccentNames { get; } = [.. Accents.Keys];

    /// <summary>Se dispara tras aplicar un tema, para que los controles que dibujan a mano repinten.</summary>
    public static event Action? Changed;

    public static Color Accent { get; private set; } = Color.Parse("#7C5CFF");
    public static bool IsLight { get; private set; }

    public static void Apply(string theme, string accent)
    {
        if (Application.Current is not { } app) return;
        var p = Themes.GetValueOrDefault(theme) ?? Themes["Oscuro"];
        var a = Color.Parse(Accents.GetValueOrDefault(accent) ?? Accents["Violeta"]);
        Accent = a; IsLight = p.Light;
        app.RequestedThemeVariant = p.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        void Set(string key, Color c) => app.Resources[key] = new SolidColorBrush(c);
        Set("VibraBg", Color.Parse(p.Bg)); Set("VibraPanel", Color.Parse(p.Panel)); Set("VibraBar", Color.Parse(p.Bar));
        Set("VibraBorder", Color.Parse(p.Border)); Set("VibraRaised", Color.Parse(p.Raised)); Set("VibraRaised2", Color.Parse(p.Raised2));
        Set("VibraText2", Color.Parse(p.Text2)); Set("VibraText3", Color.Parse(p.Text3)); Set("VibraMuted", Color.Parse(p.Muted));
        Set("VibraAccent", a);
        Set("VibraAccentHover", Mix(a, Colors.White, 0.2));
        Set("VibraAccentText", p.Light ? Mix(a, Colors.Black, 0.25) : Mix(a, Colors.White, 0.45));
        Changed?.Invoke();
    }

    /// <summary>Pincel actual de un recurso Vibra*; transparente si aún no existe.</summary>
    public static IBrush Brush(string key) =>
        Application.Current?.TryGetResource(key, null, out var r) == true && r is IBrush b ? b : Brushes.Transparent;

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
