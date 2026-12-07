using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Vibra.App;

/// <summary>Barras de espectro: <see cref="Levels"/> en 0..1 (altura relativa). Dibuja directo, sin controles hijos.</summary>
public sealed class SpectrumControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> LevelsProperty = AvaloniaProperty.Register<SpectrumControl, IReadOnlyList<double>?>(nameof(Levels));
    public static readonly StyledProperty<IReadOnlyList<double>?> PeaksProperty = AvaloniaProperty.Register<SpectrumControl, IReadOnlyList<double>?>(nameof(Peaks));
    private static readonly IBrush Bar = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse("#5B4BDB"), 0), new GradientStop(Color.Parse("#B7A6FF"), 0.7), new GradientStop(Color.Parse("#F2C0FF"), 1)],
    };
    private static readonly IBrush Cap = new SolidColorBrush(Color.Parse("#E6DEFF"));

    static SpectrumControl() => AffectsRender<SpectrumControl>(LevelsProperty, PeaksProperty);

    public IReadOnlyList<double>? Levels { get => GetValue(LevelsProperty); set => SetValue(LevelsProperty, value); }
    public IReadOnlyList<double>? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var lv = Levels;
        if (lv is null || lv.Count == 0) return;
        var w = Bounds.Width; var h = Bounds.Height;
        var slot = w / lv.Count; var bw = Math.Max(1, slot - 2);
        for (var i = 0; i < lv.Count; i++)
        {
            var bh = Math.Clamp(lv[i], 0, 1) * h;
            ctx.DrawRectangle(Bar, null, new Rect(i * slot + 1, h - bh, bw, bh));
            if (Peaks is { } pk && i < pk.Count) ctx.DrawRectangle(Cap, null, new Rect(i * slot + 1, h - Math.Clamp(pk[i], 0, 1) * h - 2, bw, 2));
        }
    }
}
