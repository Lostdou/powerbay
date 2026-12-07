using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace PowerBay.App;

/// <summary>Fader vertical del ecualizador: carril fino, tramo verde con brillo desde el cero hasta el pulgar y pulgar en píldora.</summary>
public sealed class EqFader : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<EqFader, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay, coerce: (o, v) => ((EqFader)o).Clamp(v));
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<EqFader, double>(nameof(Minimum), -12);
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<EqFader, double>(nameof(Maximum), 12);
    private static readonly Color Green = Color.FromRgb(0x19, 0xE6, 0x19);
    private bool _drag;

    static EqFader() => AffectsRender<EqFader>(ValueProperty, MinimumProperty, MaximumProperty);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    public EqFader() { Cursor = new Cursor(StandardCursorType.Hand); Focusable = true; }

    private double Clamp(double v) => Math.Clamp(Math.Round(v * 10) / 10, Minimum, Maximum);

    private const double ThumbH = 64, ThumbW = 38, Pad = 24;
    private double TravelTop => Pad + ThumbH / 2;
    private double TravelBottom => Bounds.Height - Pad - ThumbH / 2;
    private double YOf(double v) => TravelBottom - (v - Minimum) / (Maximum - Minimum) * (TravelBottom - TravelTop);
    private double ValueAt(double y) => Minimum + (TravelBottom - Math.Clamp(y, TravelTop, TravelBottom)) / (TravelBottom - TravelTop) * (Maximum - Minimum);

    public override void Render(DrawingContext ctx)
    {
        var cx = Bounds.Width / 2;
        var track = new Pen(new SolidColorBrush(Color.FromRgb(0x5C, 0x5C, 0x5C)), 2.5, lineCap: PenLineCap.Round);
        ctx.DrawLine(track, new Point(cx, Pad), new Point(cx, Bounds.Height - Pad));
        var tick = new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x6A)), 1.5);
        foreach (var y in new[] { Pad, Bounds.Height - Pad })
        {
            ctx.DrawLine(tick, new Point(cx - 22, y), new Point(cx - 14, y));
            ctx.DrawLine(tick, new Point(cx + 14, y), new Point(cx + 22, y));
        }
        var y0 = YOf(0); var yv = YOf(Value);
        if (Math.Abs(y0 - yv) > 0.5)
        {
            ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x1E, Green.R, Green.G, Green.B)), 15, lineCap: PenLineCap.Round), new Point(cx, y0), new Point(cx, yv));
            ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x40, Green.R, Green.G, Green.B)), 8, lineCap: PenLineCap.Round), new Point(cx, y0), new Point(cx, yv));
            ctx.DrawLine(new Pen(new SolidColorBrush(Green), 3.5, lineCap: PenLineCap.Round), new Point(cx, y0), new Point(cx, yv));
        }
        var thumb = new Rect(cx - ThumbW / 2, yv - ThumbH / 2, ThumbW, ThumbH);
        ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)), new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x6A)), 1.5), new RoundedRect(thumb, 17));
        ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), 3.5, lineCap: PenLineCap.Round), new Point(cx - 8, yv), new Point(cx + 8, yv));
        if (_kbd) ctx.DrawRectangle(null, new Pen(Brushes.White, 2), new RoundedRect(thumb.Inflate(3), 20));   // foco por teclado
    }

    private bool _kbd;
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 2.0 : 0.5;
        switch (e.Key)
        {
            case Key.Up or Key.Right: Value += step; break;
            case Key.Down or Key.Left: Value -= step; break;
            case Key.Home: Value = 0; break;
            default: return;
        }
        _kbd = true; e.Handled = true; InvalidateVisual();
    }
    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); _kbd = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional; InvalidateVisual(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); _kbd = false; InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) { Value = 0; return; }   // doble clic: volver a cero
        _drag = true; e.Pointer.Capture(this);
        Value = ValueAt(e.GetPosition(this).Y);
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (_drag) Value = ValueAt(e.GetPosition(this).Y); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); if (_drag) { _drag = false; e.Pointer.Capture(null); } }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); Value += e.Delta.Y > 0 ? 0.5 : -0.5; e.Handled = true; }
}

/// <summary>Perilla redonda con una muesca; se arrastra en vertical (o con la rueda). Doble clic: valor neutro.</summary>
public sealed class Knob : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<Knob, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay, coerce: (o, v) => ((Knob)o).Clamp(v));
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<Knob, double>(nameof(Minimum), -12);
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<Knob, double>(nameof(Maximum), 12);
    private bool _drag; private double _y0, _v0;

    static Knob() => AffectsRender<Knob>(ValueProperty, MinimumProperty, MaximumProperty);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    public Knob() { Cursor = new Cursor(StandardCursorType.SizeNorthSouth); Focusable = true; }

    private double Clamp(double v) => Math.Clamp(Math.Round(v * 10) / 10, Minimum, Maximum);

    public override void Render(DrawingContext ctx)
    {
        var r = Math.Min(Bounds.Width, Bounds.Height) / 2 - 3;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        ctx.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)), new Pen(_kbd ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)), 3), c, r, r);
        // de -135° (mínimo, abajo a la izquierda) a +135° (máximo, abajo a la derecha) pasando por arriba
        var t = (Value - Minimum) / (Maximum - Minimum);
        var a = (-135 + 270 * t) * Math.PI / 180;
        var p0 = new Point(c.X + Math.Sin(a) * (r - 24), c.Y - Math.Cos(a) * (r - 24));
        var p1 = new Point(c.X + Math.Sin(a) * (r - 11), c.Y - Math.Cos(a) * (r - 11));
        ctx.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)), 6, lineCap: PenLineCap.Round), p0, p1);
    }

    private bool _kbd;
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = (Maximum - Minimum) / (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 12 : 48);
        switch (e.Key)
        {
            case Key.Up or Key.Right: Value += step; break;
            case Key.Down or Key.Left: Value -= step; break;
            case Key.Home: Value = (Minimum + Maximum) / 2; break;
            default: return;
        }
        _kbd = true; e.Handled = true; InvalidateVisual();
    }
    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); _kbd = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional; InvalidateVisual(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); _kbd = false; InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) { Value = (Minimum + Maximum) / 2; return; }
        _drag = true; _y0 = e.GetPosition(this).Y; _v0 = Value; e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag) Value = _v0 + (_y0 - e.GetPosition(this).Y) / 160 * (Maximum - Minimum);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); if (_drag) { _drag = false; e.Pointer.Capture(null); } }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); Value += (e.Delta.Y > 0 ? 1 : -1) * (Maximum - Minimum) / 48; e.Handled = true; }
}
