using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace PowerBay.App;

/// <summary>Temas y acentos: reemplaza los pinceles <c>PowerBay*</c> de los recursos de la aplicación (la UI los usa con DynamicResource).</summary>
public static class ThemeService
{
    private sealed record Palette(bool Light, string Bg, string Panel, string Bar, string Border, string Raised, string Raised2, string Text2, string Text3, string Muted);

    private static readonly Dictionary<string, Palette> Themes = new()
    {
        ["Oscuro"] = new(false, "#0B0B0B", "#181818", "#1C1C1C", "#3A3A3A", "#242424", "#323232", "#A8A8A8", "#707070", "#9A9A9A"),
        ["AMOLED"] = new(false, "#000000", "#0C0C0C", "#111111", "#2E2E2E", "#181818", "#262626", "#A8A8A8", "#707070", "#9A9A9A"),
        ["Claro"] = new(true, "#F5F6F8", "#FFFFFF", "#EDEFF3", "#D9DDE5", "#E7EAF0", "#D3D8E2", "#4B5563", "#6B7280", "#5B6472"),
    };

    private static readonly Dictionary<string, string> Accents = new()
    {
        ["Blanco"] = "#FFFFFF", ["Violeta"] = "#7C5CFF", ["Océano"] = "#2D8CFF", ["Esmeralda"] = "#17A673", ["Ámbar"] = "#E08A00",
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
        var a = Color.Parse(Accents.GetValueOrDefault(accent) ?? Accents["Blanco"]);
        if (p.Light && a.R + a.G + a.B > 700) a = Color.Parse("#222222");   // el blanco no se ve sobre el tema claro
        Accent = a; IsLight = p.Light;
        app.RequestedThemeVariant = p.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        void Set(string key, Color c) => app.Resources[key] = new SolidColorBrush(c);
        Set("PowerBayBg", Color.Parse(p.Bg)); Set("PowerBayPanel", Color.Parse(p.Panel)); Set("PowerBayBar", Color.Parse(p.Bar));
        Set("PowerBayBorder", Color.Parse(p.Border)); Set("PowerBayRaised", Color.Parse(p.Raised)); Set("PowerBayRaised2", Color.Parse(p.Raised2));
        Set("PowerBayText2", Color.Parse(p.Text2)); Set("PowerBayText3", Color.Parse(p.Text3)); Set("PowerBayMuted", Color.Parse(p.Muted));
        Set("PowerBayAccent", a);
        Set("PowerBayAccentHover", Mix(a, Colors.White, 0.2));
        Set("PowerBayAccentText", p.Light ? Mix(a, Colors.Black, 0.25) : Mix(a, Colors.White, 0.45));
        Changed?.Invoke();
    }

    /// <summary>Pincel actual de un recurso PowerBay*; transparente si aún no existe.</summary>
    public static IBrush Brush(string key) =>
        Application.Current?.TryGetResource(key, null, out var r) == true && r is IBrush b ? b : Brushes.Transparent;

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
