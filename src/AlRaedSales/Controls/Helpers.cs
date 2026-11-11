using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace AlRaedSales.Controls;

/// <summary>True when the value is a non-empty string (or any non-null non-string).</summary>
public sealed class IsNotEmpty : IValueConverter
{
    public static readonly IsNotEmpty Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s ? s.Length > 0 : value is not null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public static class TabCommands
{
    /// <summary>Closes the TabItem given as parameter (handled by the main window).</summary>
    public static readonly RoutedCommand Close = new(nameof(Close), typeof(TabCommands));
}

public static class InputCommands
{
    /// <summary>Clears the target TextBox (search fields' × button).</summary>
    public static readonly RoutedCommand Clear = new(nameof(Clear), typeof(InputCommands));

    static InputCommands() =>
        CommandManager.RegisterClassCommandBinding(typeof(TextBox), new CommandBinding(Clear, (s, _) =>
        {
            var box = (TextBox)s;
            box.Clear();
            box.Focus();
        }));

    /// <summary>Touch to run the static constructor at startup.</summary>
    public static void Register() { }
}
