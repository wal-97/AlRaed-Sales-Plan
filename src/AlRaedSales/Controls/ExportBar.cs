using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Utils;
using Domain.Security;
using Utility.Properties.Langs;

namespace AlRaedSales.Controls;

/// <summary>
/// The shared print / PDF / Excel buttons of every list and report. It exports <see cref="Target"/> as shown (after
/// filtering), titled <see cref="Title"/>; a page with more to say (balances, totals) sets <see cref="Source"/> instead.
/// Printing needs Print, the files need Export; a button the user may not use is hidden, not disabled.
/// </summary>
public sealed class ExportBar : StackPanel
{
    public static readonly DependencyProperty TargetProperty =
        DependencyProperty.Register(nameof(Target), typeof(DataGrid), typeof(ExportBar));
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(ExportBar));

    public DataGrid? Target { get => (DataGrid?)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    /// <summary>Builds the table to export; when unset, the target grid is read as shown.</summary>
    public Func<ExportTable?>? Source { get; set; }

    /// <summary>A line under the title (period, account), read when exporting.</summary>
    public Func<string>? Subtitle { get; set; }

    public Button PrintButton { get; }
    public Button PdfButton { get; }
    public Button ExcelButton { get; }

    public ExportBar()
    {
        Orientation = Orientation.Horizontal;
        PrintButton = Make(Lang.Btn_Print, "printer", (_, _) => Run(Exporter.Print));
        PdfButton = Make(Lang.Btn_Pdf, "file-pdf", async (_, _) =>
        {
            if (Table() is { } t)
            {
                PdfButton!.IsEnabled = false;
                try { await Exporter.SavePdf(t); }
                finally { PdfButton.IsEnabled = true; }
            }
        });
        ExcelButton = Make(Lang.Btn_Excel, "file-excel", (_, _) => Run(t => Exporter.SaveExcel(t)));
        ExcelButton.Margin = new Thickness(0);
        PdfButton.SetResourceReference(Ui.IconBrushProperty, "Danger");
        ExcelButton.SetResourceReference(Ui.IconBrushProperty, "Success");
        Loaded += (_, _) => ApplyPermissions();
    }

    /// <summary>Shows the buttons the signed-in user may use (re-read on load: the same page can serve another user later).</summary>
    public void ApplyPermissions()
    {
        PrintButton.Visibility = SD.User.Has(Permissions.Print) ? Visibility.Visible : Visibility.Collapsed;
        PdfButton.Visibility = ExcelButton.Visibility = SD.User.Has(Permissions.Export) ? Visibility.Visible : Visibility.Collapsed;
        Visibility = PrintButton.Visibility == Visibility.Visible || PdfButton.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private Button Make(string text, string icon, RoutedEventHandler click)
    {
        var b = new Button { Content = text };
        Ui.SetIcon(b, icon);
        b.Click += click;
        Children.Add(b);
        return b;
    }

    private void Run(Action<ExportTable> action)
    {
        if (Table() is { } t) action(t);
    }

    /// <summary>The title of the definition screen the bar sits in, when none was given.</summary>
    private string ScreenTitle()
    {
        for (DependencyObject? p = this; p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p) ?? LogicalTreeHelper.GetParent(p))
            if (p is DefinitionLayout { Title: { Length: > 0 } title }) return title;
        return "";
    }

    /// <summary>The table to export, or null (with a notice) when there is nothing to export.</summary>
    public ExportTable? Table()
    {
        var t = Source is not null ? Source() : Target is null ? null : Exporter.FromGrid(Target, Title ?? ScreenTitle(), Subtitle?.Invoke() ?? "");
        if (t is null || t.Rows.Count == 0)
        {
            SD.Notify(Lang.Export_Nothing);
            return null;
        }
        return t;
    }
}
