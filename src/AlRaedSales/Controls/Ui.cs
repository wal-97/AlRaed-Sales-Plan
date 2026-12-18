using System.Windows;
using System.Windows.Media;

namespace AlRaedSales.Controls;

/// <summary>Attached properties used by the custom templates in Themes/ (icon, hint, placeholder, state brushes).</summary>
public static class Ui
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));
    public static string? GetIcon(DependencyObject o) => (string?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, string? v) => o.SetValue(IconProperty, v);

    /// <summary>
    /// A colour for a button's icon only, when the icon names a kind the user knows by its colour (Excel green,
    /// PDF red). Unset, the icon takes the button's text colour.
    /// </summary>
    public static readonly DependencyProperty IconBrushProperty = DependencyProperty.RegisterAttached(
        "IconBrush", typeof(Brush), typeof(Ui), new PropertyMetadata(null));
    public static Brush? GetIconBrush(DependencyObject o) => (Brush?)o.GetValue(IconBrushProperty);
    public static void SetIconBrush(DependencyObject o, Brush? v) => o.SetValue(IconBrushProperty, v);

    /// <summary>Small secondary text inside a button, e.g. its shortcut ("Ctrl+S").</summary>
    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached(
        "Hint", typeof(string), typeof(Ui), new PropertyMetadata(null));
    public static string? GetHint(DependencyObject o) => (string?)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string? v) => o.SetValue(HintProperty, v);

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(Ui), new PropertyMetadata(null));
    public static string? GetPlaceholder(DependencyObject o) => (string?)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string? v) => o.SetValue(PlaceholderProperty, v);

    public static readonly DependencyProperty HoverBrushProperty = DependencyProperty.RegisterAttached(
        "HoverBrush", typeof(Brush), typeof(Ui), new PropertyMetadata(null));
    public static Brush? GetHoverBrush(DependencyObject o) => (Brush?)o.GetValue(HoverBrushProperty);
    public static void SetHoverBrush(DependencyObject o, Brush? v) => o.SetValue(HoverBrushProperty, v);

    public static readonly DependencyProperty PressedBrushProperty = DependencyProperty.RegisterAttached(
        "PressedBrush", typeof(Brush), typeof(Ui), new PropertyMetadata(null));
    public static Brush? GetPressedBrush(DependencyObject o) => (Brush?)o.GetValue(PressedBrushProperty);
    public static void SetPressedBrush(DependencyObject o, Brush? v) => o.SetValue(PressedBrushProperty, v);

    /// <summary>Accent of a navigation section, tab or document (section identity colour).</summary>
    public static readonly DependencyProperty AccentProperty = DependencyProperty.RegisterAttached(
        "Accent", typeof(Brush), typeof(Ui), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));
    public static Brush? GetAccent(DependencyObject o) => (Brush?)o.GetValue(AccentProperty);
    public static void SetAccent(DependencyObject o, Brush? v) => o.SetValue(AccentProperty, v);

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(Ui), new PropertyMetadata(false));
    public static bool GetIsActive(DependencyObject o) => (bool)o.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject o, bool v) => o.SetValue(IsActiveProperty, v);

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.RegisterAttached(
        "IsExpanded", typeof(bool), typeof(Ui), new PropertyMetadata(false));
    public static bool GetIsExpanded(DependencyObject o) => (bool)o.GetValue(IsExpandedProperty);
    public static void SetIsExpanded(DependencyObject o, bool v) => o.SetValue(IsExpandedProperty, v);

    /// <summary>Icon-only (collapsed navigation).</summary>
    public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached(
        "Compact", typeof(bool), typeof(Ui), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetCompact(DependencyObject o) => (bool)o.GetValue(CompactProperty);
    public static void SetCompact(DependencyObject o, bool v) => o.SetValue(CompactProperty, v);

    public static readonly DependencyProperty ClosableProperty = DependencyProperty.RegisterAttached(
        "Closable", typeof(bool), typeof(Ui), new PropertyMetadata(true));
    public static bool GetClosable(DependencyObject o) => (bool)o.GetValue(ClosableProperty);
    public static void SetClosable(DependencyObject o, bool v) => o.SetValue(ClosableProperty, v);

    /// <summary>Field validation message shown under an input (and turns its border red).</summary>
    public static readonly DependencyProperty ErrorProperty = DependencyProperty.RegisterAttached(
        "Error", typeof(string), typeof(Ui), new PropertyMetadata(null));
    public static string? GetError(DependencyObject o) => (string?)o.GetValue(ErrorProperty);
    public static void SetError(DependencyObject o, string? v) => o.SetValue(ErrorProperty, v);
}
