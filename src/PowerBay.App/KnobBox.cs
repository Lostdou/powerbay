using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace PowerBay.App;

/// <summary>Perilla con su título arriba y el valor debajo. Todo en código: solo reenvía propiedades al <see cref="Knob"/>.</summary>
public sealed class KnobBox : UserControl
{
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<KnobBox, string>(nameof(Label), "");
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<KnobBox, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<KnobBox, double>(nameof(Minimum), 0);
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<KnobBox, double>(nameof(Maximum), 100);
    public static readonly StyledProperty<double> NeutralProperty = AvaloniaProperty.Register<KnobBox, double>(nameof(Neutral), double.NaN);
    public static readonly StyledProperty<double> ColorScaleProperty = AvaloniaProperty.Register<KnobBox, double>(nameof(ColorScale), 0.15);
    public static readonly StyledProperty<KnobArc> ArcProperty = AvaloniaProperty.Register<KnobBox, KnobArc>(nameof(Arc), KnobArc.FromMin);
    public static readonly StyledProperty<Color?> ArcColorProperty = AvaloniaProperty.Register<KnobBox, Color?>(nameof(ArcColor));
    public static readonly StyledProperty<bool> DimmedProperty = AvaloniaProperty.Register<KnobBox, bool>(nameof(Dimmed));
    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<KnobBox, string>(nameof(Unit), "%");
    public static readonly StyledProperty<bool> SignedProperty = AvaloniaProperty.Register<KnobBox, bool>(nameof(Signed));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<KnobBox, double>(nameof(Size), 112);

    private readonly Knob _knob = new();
    private readonly TextBlock _title = new() { FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _value = new() { FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Neutral { get => GetValue(NeutralProperty); set => SetValue(NeutralProperty, value); }
    public double ColorScale { get => GetValue(ColorScaleProperty); set => SetValue(ColorScaleProperty, value); }
    public KnobArc Arc { get => GetValue(ArcProperty); set => SetValue(ArcProperty, value); }
    public Color? ArcColor { get => GetValue(ArcColorProperty); set => SetValue(ArcColorProperty, value); }
    public bool Dimmed { get => GetValue(DimmedProperty); set => SetValue(DimmedProperty, value); }
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public bool Signed { get => GetValue(SignedProperty); set => SetValue(SignedProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    public KnobBox()
    {
        _knob.Minimum = 0; _knob.Maximum = 100; _knob.Arc = KnobArc.FromMin; _knob.ColorScale = 0.15; _knob.Width = _knob.Height = 112;
        _value.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("PowerBayText2"));
        _knob.PropertyChanged += (_, e) => { if (e.Property == Knob.ValueProperty) Value = _knob.Value; };
        Content = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Children = { _title, _value, _knob } };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        var p = e.Property;
        if (p == LabelProperty) _title.Text = Label;
        else if (p == ValueProperty) { _knob.Value = Value; ShowValue(); }
        else if (p == MinimumProperty) { _knob.Minimum = Minimum; _knob.Value = Value; }
        else if (p == MaximumProperty) { _knob.Maximum = Maximum; _knob.Value = Value; }
        else if (p == NeutralProperty) _knob.Neutral = Neutral;
        else if (p == ColorScaleProperty) _knob.ColorScale = ColorScale;
        else if (p == ArcProperty) _knob.Arc = Arc;
        else if (p == ArcColorProperty) _knob.ArcColor = ArcColor;
        else if (p == DimmedProperty) _knob.Dimmed = Dimmed;
        else if (p == SizeProperty) _knob.Width = _knob.Height = Size;
        else if (p == UnitProperty || p == SignedProperty) ShowValue();
    }

    private void ShowValue() => _value.Text = Signed ? $"{Value:+0;-0;0}{Unit}" : $"{Value:0}{Unit}";
}
