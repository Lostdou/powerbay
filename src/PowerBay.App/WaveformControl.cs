using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace PowerBay.App;

/// <summary>
/// Forma de onda de la pista como barras redondeadas (picos 0..1); la parte reproducida va en blanco.
/// También es la barra de búsqueda: clic o arrastre llaman a <see cref="Scrub"/> y, al soltar, a <see cref="Commit"/> (fracción 0..1).
/// </summary>
public sealed class WaveformControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> PeaksProperty = AvaloniaProperty.Register<WaveformControl, IReadOnlyList<double>?>(nameof(Peaks));
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<WaveformControl, double>(nameof(Progress));
    private const double Pitch = 10, BarW = 6;
    private static readonly IBrush Done = Brushes.White, Todo = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF));
    private bool _drag;

    static WaveformControl() => AffectsRender<WaveformControl>(PeaksProperty, ProgressProperty);

    public IReadOnlyList<double>? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public event Action<double>? Scrub;
    public event Action<double>? Commit;
    /// <summary>Flechas izquierda/derecha: segundos a saltar (alternativa por teclado al arrastre).</summary>
    public event Action<int>? Nudge;
    private bool _kbd;

    public WaveformControl() { Cursor = new Cursor(StandardCursorType.Hand); Focusable = true; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var s = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 30 : 5;
        if (e.Key == Key.Left) Nudge?.Invoke(-s); else if (e.Key == Key.Right) Nudge?.Invoke(s); else return;
        _kbd = true; e.Handled = true; InvalidateVisual();
    }
    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); _kbd = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional; InvalidateVisual(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); _kbd = false; InvalidateVisual(); }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width; var h = Bounds.Height;
        ctx.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));   // área clicable también entre las barras
        if (_kbd) ctx.DrawRectangle(null, new Pen(Brushes.White, 2), new RoundedRect(new Rect(1, 1, w - 2, h - 2), 10));
        var n = Math.Max(1, (int)(w / Pitch));
        var pk = Peaks;
        var played = _drag ? _dragFrac : Math.Clamp(Progress, 0, 1);
        for (var i = 0; i < n; i++)
        {
            double v = 0.04;   // sin forma de onda todavía: barras mínimas, la barra sigue siendo usable
            if (pk is { Count: > 0 })
            {
                int a = i * pk.Count / n, b = Math.Max(a + 1, (i + 1) * pk.Count / n);
                v = 0;
                for (var k = a; k < b && k < pk.Count; k++) v = Math.Max(v, pk[k]);
            }
            var bh = Math.Max(BarW, Math.Sqrt(Math.Clamp(v, 0, 1)) * h);   // raíz: realza los pasajes suaves
            var x = i * Pitch + (Pitch - BarW) / 2;
            ctx.DrawRectangle((i + 0.5) / n <= played ? Done : Todo, null, new RoundedRect(new Rect(x, (h - bh) / 2, BarW, bh), BarW / 2));
        }
    }

    private double _dragFrac;
    private double Frac(PointerEventArgs e) => Math.Clamp(e.GetPosition(this).X / Math.Max(1, Bounds.Width), 0, 1);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _drag = true; e.Pointer.Capture(this);
        _dragFrac = Frac(e); Scrub?.Invoke(_dragFrac); InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_drag) return;
        _dragFrac = Frac(e); Scrub?.Invoke(_dragFrac); InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_drag) return;
        _drag = false; e.Pointer.Capture(null);
        Commit?.Invoke(Frac(e)); InvalidateVisual();
    }
}
