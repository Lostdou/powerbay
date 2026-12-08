using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace PowerBay.App;

/// <summary>
/// Idioma de la interfaz (es / en / pt). El texto en español es la clave: si no hay traducción se muestra tal cual.
/// El idioma se guarda en un archivo de texto en la carpeta de datos (se lee antes de crear cualquier vista) y se aplica al iniciar.
/// </summary>
public static class Loc
{
    public static readonly (string Code, string Name)[] Languages = [("es", "Español"), ("en", "English"), ("pt", "Português")];

    private static readonly string FilePath = Path.Combine(
        Environment.GetEnvironmentVariable("POWERBAY_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerBay"),
        "language");

    private static readonly Dictionary<string, string>? Map;
    public static string Code { get; }

    static Loc()
    {
        string? saved = null;
        try { if (File.Exists(FilePath)) saved = File.ReadAllText(FilePath).Trim(); } catch { /* sin archivo: se usa el idioma del sistema */ }
        Code = Languages.Any(l => l.Code == saved) ? saved! : System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "es" => "es",
            "pt" => "pt",
            _ => "en",
        };
        Map = Code switch { "en" => Translations.En, "pt" => Translations.Pt, _ => null };
    }

    public static void Save(string code)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, code); } catch { /* sin permisos: queda el idioma actual */ }
    }

    public static string T(string es) => Map is not null && Map.TryGetValue(es, out var r) ? r : es;
    public static string F(string es, params object?[] args) => string.Format(T(es), args);

    /// <summary>Traduce los textos literales de cada control cuando se carga (XAML, menús y ventanas armadas en código).</summary>
    public static void Hook()
    {
        if (Map is null) return;
        Control.LoadedEvent.AddClassHandler<Control>((c, _) => Translate(c));
    }

    private static void Translate(Control c)
    {
        // SetCurrentValue respeta los enlaces: solo cambia lo que se ve ahora
        switch (c)
        {
            case TextBlock { Text: { } t } tb when Map!.TryGetValue(t, out var r): tb.SetCurrentValue(TextBlock.TextProperty, r); break;
            case Window { Title: { } t } w when Map!.TryGetValue(t, out var r): w.SetCurrentValue(Window.TitleProperty, r); break;
            case TextBox { PlaceholderText: { } t } tx when Map!.TryGetValue(t, out var r): tx.SetCurrentValue(TextBox.PlaceholderTextProperty, r); break;
        }
        if (c is ContentControl { Content: string s } cc && Map!.TryGetValue(s, out var r2)) cc.SetCurrentValue(ContentControl.ContentProperty, r2);
        if (c is HeaderedContentControl { Header: string h } hc && Map!.TryGetValue(h, out var r3)) hc.SetCurrentValue(HeaderedContentControl.HeaderProperty, r3);
        if (ToolTip.GetTip(c) is string tip && Map!.TryGetValue(tip, out var r4)) c.SetCurrentValue(ToolTip.TipProperty, r4);
        if (AutomationProperties.GetName(c) is { Length: > 0 } an && Map!.TryGetValue(an, out var r5)) c.SetCurrentValue(AutomationProperties.NameProperty, r5);
    }
}
