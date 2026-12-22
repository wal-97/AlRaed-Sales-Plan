using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Documents;

/// <summary>A move of the shift as the window lists it: the kind of document and the money it took in and paid out.</summary>
public sealed record ShiftMoveLine(string Type, int Count, string In, string Out);

/// <summary>
/// Closing a shift: the cash box's moves since its last count, what the books say it holds, the cash counted in it and the
/// difference (an excess or a shortage). Saving keeps the count; the shift's summary prints or saves as a PDF.
/// </summary>
public partial class ShiftCloseWindow : AppWindow
{
    private readonly CashCountService _svc = SD.Get<CashCountService>();
    private ShiftSummary? _summary;
    private bool _saved;

    public ShiftCloseWindow(int? preferredBox)
    {
        InitializeComponent();
        AddColumn(Lang.Col_Type, nameof(ShiftMoveLine.Type), false);
        AddColumn(Lang.Col_Count, nameof(ShiftMoveLine.Count), true);
        AddColumn(Lang.Shift_In, nameof(ShiftMoveLine.In), true);
        AddColumn(Lang.Shift_Out, nameof(ShiftMoveLine.Out), true);
        Loaded += async (_, _) =>
        {
            var boxes = await _svc.Boxes();
            CmbBox.ItemsSource = boxes.Select(b => new Choice<int>(b.Id, b.Name)).ToList();
            CmbBox.IsEnabled = boxes.Count > 1;
            CmbBox.SelectedValue = preferredBox is { } p && boxes.Any(b => b.Id == p) ? p : boxes.FirstOrDefault().Id;
            if (boxes.Count == 0) ShowError(Lang.Shift_NoBox);
            TxtCountedIqd.Focus();
        };
    }

    private void AddColumn(string header, string path, bool number)
    {
        var column = new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = number ? DataGridLength.Auto : new DataGridLength(1, DataGridLengthUnitType.Star) };
        if (number) column.ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(FlowDirectionProperty, FlowDirection.LeftToRight) } };
        MovesGrid.Columns.Add(column);
    }

    private int? Box => CmbBox.SelectedValue as int?;

    private async void Box_Changed(object sender, SelectionChangedEventArgs e) => await ShowSummary();

    private async Task ShowSummary()
    {
        if (Box is not { } box) return;
        var r = await _svc.Summary(box);
        if (!r.IsOk) { ShowError(UiText.For(r)); return; }
        _summary = r.Value!;
        _saved = false;
        TxtPeriod.Text = _summary.ShiftStart is { } start
            ? string.Format(Lang.Shift_Since, start.ToString("yyyy/MM/dd HH:mm", AppCulture.Culture))
            : Lang.Shift_FirstCount;
        var usd = _summary.ExpectedUsd != 0 || _summary.Moves.Any(m => m.InUsd != 0 || m.OutUsd != 0);
        MovesGrid.ItemsSource = Lines(_summary, usd);
        MovesGrid.Visibility = _summary.Moves.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtNoMoves.Visibility = _summary.Moves.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        TxtExpected.Text = AppCulture.FormatMoney(_summary.ExpectedIqd, Currency.IQD);
        TxtExpectedUsd.Text = AppCulture.FormatMoney(_summary.ExpectedUsd, Currency.USD);
        UsdRow.Visibility = usd ? Visibility.Visible : Visibility.Collapsed;
        UpdateDifference();
    }

    /// <summary>Each kind of document on a line, dinars and (when the box holds any) dollars in their own figures.</summary>
    private static List<ShiftMoveLine> Lines(ShiftSummary s, bool usd) => s.Moves.Select(m =>
    {
        string Money(decimal iqd, decimal dollars) => usd && dollars != 0
            ? $"{AppCulture.FormatMoney(iqd, Currency.IQD)} + {AppCulture.FormatMoney(dollars, Currency.USD)}"
            : AppCulture.FormatMoney(iqd, Currency.IQD);
        var type = EnumText.For(m.Type) + (m.Reversal ? " " + Lang.Rep_ReversalTag : "");
        return new ShiftMoveLine(type, m.Count, Money(m.InIqd, m.InUsd), Money(m.OutIqd, m.OutUsd));
    }).ToList();

    private void Counted_Changed(object sender, TextChangedEventArgs e) => UpdateDifference();

    /// <summary>Counted minus expected: green and "excess" above, red and "shortage" below, nothing until something is typed.</summary>
    private void UpdateDifference()
    {
        if (_summary is null) return;
        Show(TxtDifference, TxtCountedIqd.Text, _summary.ExpectedIqd, Currency.IQD);
        Show(TxtDifferenceUsd, TxtCountedUsd.Text, _summary.ExpectedUsd, Currency.USD);

        static void Show(TextBlock target, string typed, decimal expected, Currency currency)
        {
            if (string.IsNullOrWhiteSpace(typed) || !Numbers.TryParse(typed, out var counted))
            {
                target.Text = "";
                return;
            }
            var diff = counted - expected;
            target.Text = diff == 0 ? AppCulture.FormatMoney(0, currency)
                : $"{(diff > 0 ? "+" : "")}{AppCulture.FormatMoney(diff, currency)}";
            target.SetResourceReference(TextBlock.ForegroundProperty, diff == 0 ? "Text.Primary" : diff > 0 ? "Success" : "Danger");
            target.ToolTip = diff == 0 ? Lang.Shift_Balanced : diff > 0 ? Lang.Shift_Excess : Lang.Shift_Shortage;
        }
    }

    private bool ReadCounted(TextBox box, out decimal value, bool required)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(box.Text) && !required) return true;
        if (Numbers.TryParse(box.Text, out value) && value >= 0) return true;
        ShowError(Lang.Shift_CountInvalid);
        box.Focus();
        return false;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Box is not { } box || _summary is null) return;
        if (_saved) { ShowError(Lang.Shift_AlreadySaved); return; }
        if (!ReadCounted(TxtCountedIqd, out var iqd, required: true)) return;
        if (!ReadCounted(TxtCountedUsd, out var usd, required: false)) return;
        BtnSave.IsEnabled = false;
        try
        {
            var r = await _svc.Record(box, iqd, usd, TxtNotes.Text);
            if (!r.IsOk) { ShowError(UiText.For(r)); return; }
            _saved = true;
            TxtError.Visibility = Visibility.Collapsed;
            var diff = iqd - _summary.ExpectedIqd;
            SD.Notify(diff == 0 ? Lang.Shift_SavedBalanced
                : string.Format(diff > 0 ? Lang.Shift_SavedExcess : Lang.Shift_SavedShortage, AppCulture.FormatMoney(Math.Abs(diff), Currency.IQD)),
                diff == 0 ? NotifyKind.Success : NotifyKind.Info);
        }
        finally { BtnSave.IsEnabled = true; }
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (Report(print: true) is { } html) Printing.Open(html);
    }

    private async void Pdf_Click(object sender, RoutedEventArgs e)
    {
        if (Report(print: false) is { } html) await Exporter.SavePdf(html, Lang.Shift_Title);
    }

    /// <summary>The shift's summary in the program's report design: the moves, then expected, counted and the difference.</summary>
    private string? Report(bool print)
    {
        if (_summary is null) return null;
        var usd = UsdRow.Visibility == Visibility.Visible;
        var rows = Lines(_summary, usd).Select(l => (IReadOnlyList<string>)[l.Type, l.Count.ToString(AppCulture.Culture), l.In, l.Out]).ToList();
        var columns = new List<Printing.ReportColumn>
        {
            new(Lang.Col_Type, false), new(Lang.Col_Count, true), new(Lang.Shift_In, true), new(Lang.Shift_Out, true),
        };
        var summary = new List<(string, string)> { (Lang.Shift_Expected, AppCulture.FormatMoney(_summary.ExpectedIqd, Currency.IQD)) };
        if (Numbers.TryParse(TxtCountedIqd.Text, out var counted))
        {
            summary.Add((Lang.Shift_Counted, AppCulture.FormatMoney(counted, Currency.IQD)));
            summary.Add((Lang.Shift_Difference, AppCulture.FormatMoney(counted - _summary.ExpectedIqd, Currency.IQD)));
        }
        if (usd)
        {
            summary.Add((Lang.Shift_ExpectedUsd, AppCulture.FormatMoney(_summary.ExpectedUsd, Currency.USD)));
            if (Numbers.TryParse(TxtCountedUsd.Text, out var countedUsd))
                summary.Add((Lang.Shift_CountedUsd, AppCulture.FormatMoney(countedUsd, Currency.USD)));
        }
        summary.Add((Lang.Col_User, SD.User.UserName));
        var subtitle = $"{Lang.Lbl_CashBox}: {_summary.CashBox}  {TxtPeriod.Text}";
        return Printing.ReportHtml(Lang.Shift_Title, subtitle, columns, rows, summary, print);
    }

    private void ShowError(string text)
    {
        TxtError.Text = text;
        TxtError.Visibility = Visibility.Visible;
    }
}
