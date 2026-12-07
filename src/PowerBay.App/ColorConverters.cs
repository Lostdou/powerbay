using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace PowerBay.App;

public static class ColorConverters
{
    /// <summary>"#RRGGBB" a pincel (los colores de los círculos de categoría).</summary>
    public static readonly IValueConverter ToBrush = new FuncValueConverter<string?, IBrush?>(s => s is null ? null : new SolidColorBrush(Color.Parse(s)));
}
