using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Accounts;

public partial class PageCashBoxBalances : UserControl
{
    private readonly CashBoxSalesDataServices _service = SD.Get<CashBoxSalesDataServices>();
    private bool _ready;
    private int _requestVersion;
    private int? _selectedCashBoxId;
    private decimal _summaryIqd;
    private decimal _summaryUsd;

    public PageCashBoxBalances()
    {
        InitializeComponent();
        DpDate.SelectedDate = DateTime.Today;
        // Exports what is shown: the boxes, or the sales of the box opened, with the totals line.
        ExportBar.Source = () => DetailsView.Visibility == Visibility.Visible
            ? Exporter.FromGrid(DetailsGrid, Lang.CashBoxBalances_Title, $"{TxtCashBoxName.Text} - {DpDate.SelectedDate:yyyy/MM/dd}")
            : Exporter.FromGrid(CashBoxesGrid, Lang.CashBoxBalances_Title, $"{DpDate.SelectedDate:yyyy/MM/dd}",
                [(Lang.Export_Totals, TxtTotals.Text)]);
        Loaded += async (_, _) =>
        {
            if (_ready) return;
            _ready = true;
            await RefreshDate();
        };
    }

    private async void Date_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) await RefreshDate();
    }

    private async Task RefreshDate()
    {
        var version = ++_requestVersion;
        var date = SelectedDate;
        var balances = await _service.TotalsByCashBox(date);
        if (version != _requestVersion) return;

        CashBoxesGrid.ItemsSource = balances.Select(r => new CashBoxBalanceView(r.CashBoxId, r.CashBoxName,
            Money(r.TotalIqd, Currency.IQD), Money(r.TotalUsd, Currency.USD),
            Money(r.BalanceIqd, Currency.IQD), Money(r.BalanceUsd, Currency.USD))).ToList();
        BoxesEmpty.Visibility = balances.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _summaryIqd = balances.Sum(r => r.TotalIqd);
        _summaryUsd = balances.Sum(r => r.TotalUsd);
        if (DetailsView.Visibility != Visibility.Visible) TxtTotals.Text = TotalsText(_summaryIqd, _summaryUsd);

        if (_selectedCashBoxId is int cashBoxId && DetailsView.Visibility == Visibility.Visible)
        {
            var details = await _service.SalesDetails(cashBoxId, date);
            if (version != _requestVersion) return;
            ShowDetails(details);
        }
    }

    private async void CashBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CashBoxesGrid.SelectedItem is not CashBoxBalanceView row) return;
        _selectedCashBoxId = row.Id;
        SummaryView.Visibility = Visibility.Collapsed;
        DetailsView.Visibility = Visibility.Visible;
        TxtCashBoxName.Text = row.Name;

        var version = ++_requestVersion;
        var details = await _service.SalesDetails(row.Id, SelectedDate);
        if (version == _requestVersion) ShowDetails(details);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        ++_requestVersion;
        _selectedCashBoxId = null;
        CashBoxesGrid.SelectedItem = null;
        DetailsView.Visibility = Visibility.Collapsed;
        SummaryView.Visibility = Visibility.Visible;
        TxtTotals.Text = TotalsText(_summaryIqd, _summaryUsd);
    }

    private void ShowDetails(IReadOnlyList<CashBoxSalesDetailRow> rows)
    {
        DetailsGrid.ItemsSource = rows.Select(r => new CashBoxDetailView(
            r.ProductName, AppCulture.FormatQuantity(r.Quantity), EnumText.For(r.Currency),
            Money(r.SalePrice, r.Currency), Money(r.Total, r.Currency), r.WarehouseName)).ToList();
        TxtDetailsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtTotals.Text = TotalsText(rows.Where(r => r.Currency == Currency.IQD).Sum(r => r.Total),
            rows.Where(r => r.Currency == Currency.USD).Sum(r => r.Total));
    }

    private DateOnly SelectedDate => DateOnly.FromDateTime(DpDate.SelectedDate ?? DateTime.Today);

    private static string Money(decimal amount, Currency currency) =>
        $"{AppCulture.FormatMoney(amount, currency)} {EnumText.For(currency)}";

    private static string TotalsText(decimal iqd, decimal usd) =>
        $"{Lang.CashBoxBalances_Total}: {Money(iqd, Currency.IQD)}    {Money(usd, Currency.USD)}";

    private sealed record CashBoxBalanceView(int Id, string Name, string Iqd, string Usd, string BalanceIqd, string BalanceUsd);
    private sealed record CashBoxDetailView(string ProductName, string Quantity, string CurrencyName,
        string SalePrice, string Total, string WarehouseName);
}
