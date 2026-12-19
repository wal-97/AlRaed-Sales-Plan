using System.Globalization;

namespace Utility;

/// <summary>
/// ar-IQ adjusted for data entry: Latin digits, '.' decimal separator, ',' group separator,
/// plain '-' sign with no direction marks, Gregorian calendar.
/// </summary>
public static class AppCulture
{
    private static readonly Lazy<CultureInfo> _culture = new(Build);

    public static CultureInfo Culture => _culture.Value;

    private static CultureInfo Build()
    {
        var c = (CultureInfo)new CultureInfo("ar-IQ").Clone();
        c.DateTimeFormat.Calendar = new GregorianCalendar();
        c.DateTimeFormat.ShortDatePattern = "yyyy/MM/dd";
        c.DateTimeFormat.LongDatePattern = "yyyy/MM/dd";
        c.DateTimeFormat.DateSeparator = "/";
        c.DateTimeFormat.ShortTimePattern = "HH:mm";
        c.DateTimeFormat.LongTimePattern = "HH:mm:ss";
        c.DateTimeFormat.TimeSeparator = ":";

        var n = c.NumberFormat;
        n.NumberDecimalSeparator = ".";
        n.NumberGroupSeparator = ",";
        n.CurrencyDecimalSeparator = ".";
        n.CurrencyGroupSeparator = ",";
        n.PercentDecimalSeparator = ".";
        n.PercentGroupSeparator = ",";
        n.NegativeSign = "-";
        n.PositiveSign = "+";
        n.NumberNegativePattern = 1;   // -n
        n.PercentSymbol = "%";
        n.NativeDigits = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
        n.DigitSubstitution = DigitShapes.None;
        return CultureInfo.ReadOnly(c);
    }

    public static void Apply()
    {
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }

    /// <summary>Display format: IQD without fractions, USD with 2 decimals.</summary>
    public static string FormatMoney(decimal value, Currency currency) =>
        value.ToString(currency == Currency.USD ? "#,0.00" : "#,0", Culture);

    public static string FormatQuantity(decimal value) => value.ToString("#,0.####", Culture);

    /// <summary>
    /// Reads a number as typed in an input: Latin digits, '.' as the decimal point, optional leading sign.
    /// A comma is accepted only as a well-formed thousands separator ("30,000"); anything else
    /// with a comma is rejected rather than guessed ("1,5" must not become 15).
    /// </summary>
    public static bool TryParseInput(string? text, out decimal value)
    {
        var s = (text ?? "").Trim();
        if (s.Contains(','))
        {
            if (!Grouped.IsMatch(s)) { value = 0; return false; }
            s = s.Replace(",", "");
        }
        return decimal.TryParse(s,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            Culture, out value);
    }

    private static readonly System.Text.RegularExpressions.Regex Grouped =
        new(@"^[+-]?\d{1,3}(,\d{3})+(\.\d+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Full stored value for editable fields, with thousands separators and no rounding.</summary>
    public static string FormatInput(decimal value) => value.ToString("#,0.####", Culture);
}
