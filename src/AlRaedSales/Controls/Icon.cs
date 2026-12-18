using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AlRaedSales.Controls;

/// <summary>A line icon from Themes/Icons.xaml ("Icon.&lt;Kind&gt;"), stroked with the inherited Foreground.</summary>
public class Icon : Control
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(Icon),
        new PropertyMetadata(null, (d, _) => ((Icon)d).UpdateData()));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(Icon),
        new PropertyMetadata(16d));

    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(nameof(StrokeThickness),
        typeof(double), typeof(Icon), new PropertyMetadata(1.75));

    static Icon() => DefaultStyleKeyProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(typeof(Icon)));

    public Icon() => Loaded += (_, _) => { if (Data is null) UpdateData(); };

    public string? Kind { get => (string?)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }

    /// <summary>Marks read the same in both directions: mirrored by the right-to-left layout, the tick turns into a "⌄".</summary>
    private static readonly HashSet<string> NeverMirrored = ["check"];

    private void UpdateData()
    {
        Data = Kind is null ? null : (TryFindResource("Icon." + Kind) ?? Application.Current?.TryFindResource("Icon." + Kind)) as Geometry;
        if (Kind is not null && NeverMirrored.Contains(Kind)) FlowDirection = FlowDirection.LeftToRight;
        else ClearValue(FlowDirectionProperty);
    }
}
