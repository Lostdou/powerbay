using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PowerBay.App;

/// <summary>Barras de espectro: <see cref="Levels"/> en 0..1 (altura relativa). Dibuja directo, sin controles hijos.</summary>
public sealed class SpectrumControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> LevelsProperty = AvaloniaProperty.Register<SpectrumControl, IReadOnlyList<double>?>(nameof(Levels));
    public static readonly StyledProperty<IReadOnlyList<double>?> PeaksProperty = AvaloniaProperty.Register<SpectrumControl, IReadOnlyList<double>?>(nameof(Peaks));
    private IBrush _bar = Brushes.Transparent, _cap = Brushes.White;

    private void Rebuild()
    {
        var a = ThemeService.Accent;
        Color Mix(Color c, Color d, double t) => Color.FromRgb((byte)(c.R + (d.R - c.R) * t), (byte)(c.G + (d.G - c.G) * t), (byte)(c.B + (d.B - c.B) * t));
        _bar = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            GradientStops = [new GradientStop(Mix(a, Colors.Black, 0.25), 0), new GradientStop(Mix(a, Colors.White, 0.4), 0.7), new GradientStop(Mix(a, Colors.White, 0.75), 1)],
        };
        _cap = new SolidColorBrush(Mix(a, Colors.White, 0.85));
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); ThemeService.Changed += Rebuild; Rebuild(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { ThemeService.Changed -= Rebuild; base.OnDetachedFromVisualTree(e); }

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
            ctx.DrawRectangle(_bar, null, new Rect(i * slot + 1, h - bh, bw, bh));
            if (Peaks is { } pk && i < pk.Count) ctx.DrawRectangle(_cap, null, new Rect(i * slot + 1, h - Math.Clamp(pk[i], 0, 1) * h - 2, bw, 2));
        }
    }
}
