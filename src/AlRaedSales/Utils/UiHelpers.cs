using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

public sealed record Choice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

public static class EnumText
{
    /// <summary>Text for an enum value from Lang.resx key "Enum_{Type}_{Value}".</summary>
    public static string For(Enum value) =>
        Lang.ResourceManager.GetString($"Enum_{value.GetType().Name}_{value}", Lang.Culture) ?? value.ToString();

    public static List<Choice<T>> Items<T>(params T[] except) where T : struct, Enum =>
        Enum.GetValues<T>().Where(v => !except.Contains(v)).Select(v => new Choice<T>(v, For(v))).ToList();
}

/// <summary>Binds an enum value to its Lang text in grids.</summary>
public sealed class EnumTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Enum e ? EnumText.For(e) : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Lang.Yes : Lang.No;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A display converter whose text stands for a number: the exports take the number, so Excel can add it up.</summary>
public interface INumberConverter
{
    decimal? Number(object? value, object? parameter);
}

/// <summary>Read-only money display (grids): IQD without fractions, USD with two decimals.</summary>
public sealed class MoneyConverter : IValueConverter, INumberConverter
{
    public decimal? Number(object? value, object? parameter) => value as decimal?;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var currency = parameter is Currency c ? c : Currency.IQD;
        return value is decimal d ? AppCulture.FormatMoney(d, currency) : "";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public static class PageKeys
{
    /// <summary>F1 = new, Ctrl+S = save (shared by every definition page).</summary>
    public static void Attach(UIElement page, Action onNew, Func<Task> onSave)
    {
        page.InputBindings.Add(new KeyBinding(new RelayCommand(onNew), Key.F1, ModifierKeys.None));
        page.InputBindings.Add(new KeyBinding(new RelayCommand(async () => await onSave()), Key.S, ModifierKeys.Control));
    }
}

public static class Numbers
{
    /// <summary>Parses a Latin-digit decimal as typed (no rounding).</summary>
    public static bool TryParse(string? text, out decimal value) => AppCulture.TryParseInput(text, out value);

    /// <summary>Full stored value for editable fields; never the rounded display.</summary>
    public static string Edit(decimal value) => AppCulture.FormatInput(value);
}

public static class Grids
{
    public static DataGridTextColumn Text(string header, string path, double width = 1, bool star = true) => new()
    {
        Header = header, Binding = new Binding(path),
        Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width),
    };
}
