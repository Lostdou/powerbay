using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Vibra.App;

/// <summary>Forma de onda de la pista (picos 0..1) con la parte ya reproducida resaltada. Se dibuja detrás de la barra de búsqueda.</summary>
public sealed class WaveformControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> PeaksProperty = AvaloniaProperty.Register<WaveformControl, IReadOnlyList<double>?>(nameof(Peaks));
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<WaveformControl, double>(nameof(Progress));

    static WaveformControl() => AffectsRender<WaveformControl>(PeaksProperty, ProgressProperty);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); ThemeService.Changed += InvalidateVisual; }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { ThemeService.Changed -= InvalidateVisual; base.OnDetachedFromVisualTree(e); }

    public IReadOnlyList<double>? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var pk = Peaks;
        if (pk is null || pk.Count == 0) return;
        var w = Bounds.Width; var h = Bounds.Height; var slot = w / pk.Count; var mid = h / 2;
        IBrush done = ThemeService.Brush("VibraAccentText"), todo = ThemeService.Brush("VibraRaised2");
        var played = Math.Clamp(Progress, 0, 1) * pk.Count;
        for (var i = 0; i < pk.Count; i++)
        {
            var bh = Math.Max(2, Math.Sqrt(Math.Clamp(pk[i], 0, 1)) * h);   // raíz: realza los pasajes suaves
            ctx.DrawRectangle(i < played ? done : todo, null, new Rect(i * slot, mid - bh / 2, Math.Max(1, slot - 1), bh));
        }
    }
}
