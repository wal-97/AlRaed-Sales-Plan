using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AlRaedSales.Controls;

/// <summary>A page that can refuse to close silently (unsaved edits).</summary>
public interface IDirtyAware
{
    bool IsDirty { get; }
}

/// <summary>
/// Shared layout of every definition screen (pattern A, design system §3.2), as a templated control so pages can
/// name the elements they place in its slots. Template: Themes/Layouts.xaml. It also tracks unsaved edits:
/// any text, check or selection change inside the form card marks it dirty; pages call <see cref="MarkClean"/>
/// after loading or saving.
/// </summary>
[TemplatePart(Name = "PART_FormCard", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_FormColumn", Type = typeof(ColumnDefinition))]
public sealed class DefinitionLayout : Control, IDirtyAware
{
    public static readonly DependencyProperty TitleProperty = Reg(nameof(Title), typeof(string));
    public static readonly DependencyProperty SubtitleProperty = Reg(nameof(Subtitle), typeof(string));
    public static readonly DependencyProperty FormTitleProperty = Reg(nameof(FormTitle), typeof(string));
    public static readonly DependencyProperty HeaderActionsProperty = Reg(nameof(HeaderActions), typeof(object));
    public static readonly DependencyProperty FormProperty = Reg(nameof(Form), typeof(object));
    public static readonly DependencyProperty FormActionsProperty = Reg(nameof(FormActions), typeof(object));
    public static readonly DependencyProperty ToolbarProperty = Reg(nameof(Toolbar), typeof(object));
    public static readonly DependencyProperty ListProperty = Reg(nameof(List), typeof(object));
    public static readonly DependencyProperty FooterProperty = Reg(nameof(Footer), typeof(object));

    private static DependencyProperty Reg(string name, Type type) => DependencyProperty.Register(name, type, typeof(DefinitionLayout));

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => (string?)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public string? FormTitle { get => (string?)GetValue(FormTitleProperty); set => SetValue(FormTitleProperty, value); }
    public object? HeaderActions { get => GetValue(HeaderActionsProperty); set => SetValue(HeaderActionsProperty, value); }
    public object? Form { get => GetValue(FormProperty); set => SetValue(FormProperty, value); }
    public object? FormActions { get => GetValue(FormActionsProperty); set => SetValue(FormActionsProperty, value); }
    public object? Toolbar { get => GetValue(ToolbarProperty); set => SetValue(ToolbarProperty, value); }
    public object? List { get => GetValue(ListProperty); set => SetValue(ListProperty, value); }
    public object? Footer { get => GetValue(FooterProperty); set => SetValue(FooterProperty, value); }

    public bool IsDirty { get; private set; }

    private FrameworkElement? _formCard;
    private ColumnDefinition? _formColumn;

    public DefinitionLayout()
    {
        SetResourceReference(StyleProperty, typeof(DefinitionLayout));
        Focusable = false;
        SizeChanged += (_, _) => { if (_formColumn is not null) _formColumn.Width = new GridLength(ActualWidth < 1100 ? 360 : 420); };
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _formColumn = GetTemplateChild("PART_FormColumn") as ColumnDefinition;
        _formCard = GetTemplateChild("PART_FormCard") as FrameworkElement;
        if (_formCard is null) return;
        // Handler delegate types must match each routed event's handler type.
        _formCard.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => Touched(e)));
        _formCard.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((s, e) => Touched(e)));
        _formCard.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((s, e) => Touched(e)));
        _formCard.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((s, e) => Touched(e)));
        _formCard.AddHandler(PasswordBox.PasswordChangedEvent, new RoutedEventHandler((s, e) => Touched(e)));
    }

    private void Touched(RoutedEventArgs e)
    {
        // Selecting rows in a grid inside the form is navigation, not an edit.
        if (e.OriginalSource is DataGrid && e.RoutedEvent == Selector.SelectionChangedEvent) return;
        IsDirty = true;
    }

    public void MarkClean() => IsDirty = false;

    /// <summary>For edits that raise no input event inside the form card (adding or removing rows by button).</summary>
    public void MarkDirty() => IsDirty = true;
}
