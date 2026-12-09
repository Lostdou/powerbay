using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace PowerBay.App;

/// <summary>
/// Índice A–Z dibujado a mano. Cada letra ocupa una franja exacta de alto/N (sin redondeo acumulado, que con un
/// UniformGrid empujaba la última letra fuera del control); si no entran todas, muestra una de cada k sin mover
/// ninguna de su franja, así la posición del puntero sigue mapeando linealmente a la letra.
/// </summary>
public sealed class AlphaIndex : Control
{
    public static readonly StyledProperty<IReadOnlyList<string>?> LettersProperty = AvaloniaProperty.Register<AlphaIndex, IReadOnlyList<string>?>(nameof(Letters));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<AlphaIndex, IBrush?>(nameof(Foreground), Brushes.White);
    public static readonly StyledProperty<double> FontSizeProperty = AvaloniaProperty.Register<AlphaIndex, double>(nameof(FontSize), 10);

    /// <summary>Alto mínimo de franja por letra visible: por debajo, las letras se tocan.</summary>
    private const double MinSlot = 15;

    static AlphaIndex() => AffectsRender<AlphaIndex>(LettersProperty, ForegroundProperty, FontSizeProperty);

    public IReadOnlyList<string>? Letters { get => GetValue(LettersProperty); set => SetValue(LettersProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var size = Bounds.Size;
        ctx.FillRectangle(Brushes.Transparent, new Rect(size));   // toda la franja recibe el puntero, no solo las letras
        var letters = Letters;
        if (letters is not { Count: > 0 } || size.Height <= 0) return;

        var slot = size.Height / letters.Count;
        var step = Math.Max(1, (int)Math.Ceiling(MinSlot / slot));
        // con poco alto: una de cada `step`, y siempre la última para que el índice se lea completo
        var shown = new List<int>();
        for (var i = 0; i < letters.Count; i += step) shown.Add(i);
        var last = letters.Count - 1;
        if (shown[^1] != last)
        {
            if ((last - shown[^1]) * slot < MinSlot) shown[^1] = last;   // pegada a la anterior: la reemplaza
            else shown.Add(last);
        }

        var typeface = new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, FontWeight.Bold);
        foreach (var i in shown)
        {
            var ft = new FormattedText(letters[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, FontSize, Foreground);
            var cy = (i + 0.5) * slot;
            ctx.DrawText(ft, new Point((size.Width - ft.Width) / 2, cy - ft.Height / 2));
        }
    }
}
