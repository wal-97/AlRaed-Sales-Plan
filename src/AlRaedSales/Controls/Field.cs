using System.Windows;
using System.Windows.Controls;

namespace AlRaedSales.Controls;

/// <summary>
/// A labelled input of the document screens: icon and full label above its content. Every document header,
/// entry row and amounts card is built from it, so one change to its template (Themes/Layouts.xaml) reaches all.
/// </summary>
public sealed class Field : ContentControl
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(Field));
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(string), typeof(Field));

    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public Field() => SetResourceReference(StyleProperty, typeof(Field));
}
