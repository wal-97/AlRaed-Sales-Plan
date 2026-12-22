using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AlRaedSales.Utils;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Microsoft.Win32;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Reports;

public enum ReportKind
{
    Sales = 1, Purchases, SaleReturns, PurchaseReturns, Quotations, StockIn, StockOut, Transfers, Damages, Adjustments,
    Receipts, Payments, Expenses, Profit, LosingSales, Statement, Stock, ItemMovement, TrialBalance, Audit,
    AccountOpenings, AccountTransfers, StockAlerts, InstallmentsLate, InstallmentsDue, CashBoxDay, DebtAging,
    SalesSummary, BestSellers, Stagnant, Incomes, CashCounts, ProductStatement, PeriodProfit,
}

/// <summary>A figure of the product statement's header (and of its printout).</summary>
public sealed record ReportFigure(string Label, string Value);

public sealed record StatementSummaryRow(string Type, int Count, decimal Iqd, decimal Usd);

/// <summary>An account in the account filter: its kind is shown as a tag; Value null is "all".</summary>
public sealed record AccountChoice(int? Value, string Text, AccountKind? Kind, string? KindText);

/// <summary>All reports on one screen; the group decides which reports are offered first.</summary>
public partial class PageReports : UserControl
{
    private readonly ReportService _svc = SD.Get<ReportService>();
    private IList? _rows;
    private bool _initialized;
    private bool _allStatementMovements;
    private bool _detailedShown;
    private AccountChoice? _statementAccount;
    private (ReportKind Kind, DateTime? From, DateTime? To, int? Product)? _pendingReport;
    private ProductStatementData? _productStatement;
    private PeriodBy _periodShownBy;

    /// <summary>
    /// Selects a report of this page and runs it (for links from other screens, such as the home alerts and figures),
    /// over the given days when they are given.
    /// </summary>
    public async Task ShowReport(ReportKind kind, DateTime? from = null, DateTime? to = null, int? productId = null)
    {
        if (!_initialized || CmbWarehouse.ItemsSource is null) { _pendingReport = (kind, from, to, productId); return; }
        if (from is not null) DpFrom.SelectedDate = from;
        if (to is not null) DpTo.SelectedDate = to;
        CmbReport.SelectedValue = kind;
        if (productId is not null) CmbProduct.SelectedValue = productId;
        if (Kind == kind) await RefreshReports(false);
    }

    /// <summary>Cash boxes first (the main box on top), then customers, suppliers, expenses and system accounts.</summary>
    private static int KindOrder(AccountKind k) => k switch
    {
        AccountKind.CashBox => 0, AccountKind.Customer => 1, AccountKind.Supplier => 2, AccountKind.Expense => 3, AccountKind.Revenue => 4, _ => 5,
    };

    private static readonly Dictionary<ReportKind, DocumentType> DocTypes = new()
    {
        [ReportKind.Sales] = DocumentType.Sale, [ReportKind.Purchases] = DocumentType.Purchase, [ReportKind.SaleReturns] = DocumentType.SaleReturn,
        [ReportKind.PurchaseReturns] = DocumentType.PurchaseReturn, [ReportKind.Quotations] = DocumentType.Quotation,
        [ReportKind.StockIn] = DocumentType.StockIn, [ReportKind.StockOut] = DocumentType.StockOut, [ReportKind.Transfers] = DocumentType.Transfer,
        [ReportKind.Damages] = DocumentType.Damage, [ReportKind.Adjustments] = DocumentType.StockAdjustment,
        [ReportKind.Receipts] = DocumentType.Receipt, [ReportKind.Payments] = DocumentType.Payment, [ReportKind.Expenses] = DocumentType.Expense,
        [ReportKind.Incomes] = DocumentType.Income,
        [ReportKind.AccountOpenings] = DocumentType.AccountOpening, [ReportKind.AccountTransfers] = DocumentType.AccountTransfer,
    };

    public PageReports(string group)
    {
        InitializeComponent();
        var kinds = group switch
        {
            "lists" => new[] { ReportKind.Sales, ReportKind.Purchases, ReportKind.SaleReturns, ReportKind.PurchaseReturns, ReportKind.Quotations,
                ReportKind.Receipts, ReportKind.Payments, ReportKind.Expenses, ReportKind.Incomes, ReportKind.AccountOpenings, ReportKind.AccountTransfers },
            // The logs under each menu open on their own documents first.
            "sales-log" => [ReportKind.Sales, ReportKind.SaleReturns, ReportKind.Quotations],
            "purchases-log" => [ReportKind.Purchases, ReportKind.PurchaseReturns],
            "vouchers-log" => [ReportKind.Receipts, ReportKind.Payments, ReportKind.Expenses, ReportKind.Incomes, ReportKind.AccountOpenings, ReportKind.AccountTransfers],
            "stock-log" => [ReportKind.ItemMovement, ReportKind.ProductStatement, ReportKind.Stock, ReportKind.StockAlerts, ReportKind.Stagnant, ReportKind.StockIn, ReportKind.StockOut, ReportKind.Transfers, ReportKind.Damages, ReportKind.Adjustments],
            "profit" => [ReportKind.Profit, ReportKind.PeriodProfit, ReportKind.LosingSales],
            "sales" => [ReportKind.SalesSummary, ReportKind.BestSellers],
            "stock" => [ReportKind.Stock, ReportKind.StockAlerts, ReportKind.Stagnant, ReportKind.ItemMovement, ReportKind.ProductStatement, ReportKind.StockIn, ReportKind.StockOut, ReportKind.Transfers, ReportKind.Damages, ReportKind.Adjustments],
            "accounts" => [ReportKind.Statement, ReportKind.DebtAging, ReportKind.CashBoxDay, ReportKind.CashCounts, ReportKind.TrialBalance],
            "installments" => [ReportKind.InstallmentsLate, ReportKind.InstallmentsDue],
            _ => [ReportKind.Audit],
        };
        TxtTitle.Text = group switch
        {
            "lists" => Lang.Nav_RepLists, "sales-log" or "purchases-log" => Lang.Nav_PreviousLists, "vouchers-log" => Lang.Nav_VouchersLog,
            "stock-log" => Lang.Nav_StockLog, "sales" => Lang.Nav_RepSales, "installments" => Lang.Nav_RepInstallments, "profit" => Lang.Nav_RepProfit, "stock" => Lang.Nav_RepStock, "accounts" => Lang.Nav_RepAccounts,
            _ => Lang.Nav_Audit,
        };
        TxtSubtitle.Text = Lang.Rep_Sub;
        CmbReport.ItemsSource = kinds.Select(k => new Choice<ReportKind>(k, EnumText.For(k))).ToList();
        DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        DpTo.SelectedDate = DateTime.Today;
        ExportBar.Source = ScreenTable;
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            // The report is chosen first: choosing it resets the results, so it must not run after a statement already shows.
            CmbReport.SelectedIndex = 0;
            var accounts = await SD.Get<AccountDataServices>().List();
            var accItems = new List<AccountChoice> { new(null, Lang.All, null, null) };
            accItems.AddRange(accounts
                .OrderBy(a => KindOrder(a.Kind)).ThenBy(a => a.SystemCode == SystemAccounts.MainCashBox ? 0 : 1).ThenBy(a => a.Name)
                .Select(a => new AccountChoice(a.Id, a.Name, a.Kind, EnumText.For(a.Kind))));
            CmbAccount.ItemsSource = accItems;
            CmbAccount.SelectedIndex = 0;
            CmbProduct.ItemsSource = await SD.Get<ProductDataServices>().Search(take: 5000);
            var whs = new List<Choice<int?>> { new(null, Lang.All) };
            whs.AddRange((await SD.Get<WarehouseDataServices>().List()).Select(w => new Choice<int?>(w.Id, w.Name)));
            CmbWarehouse.ItemsSource = whs;
            CmbWarehouse.SelectedIndex = 0;
            if (SD.User.Has(Permissions.UsersManage))
            {
                var users = new List<Choice<int?>> { new(null, Lang.All) };
                users.AddRange((await SD.Get<EntityDB.ServicesFolder.UserFolder.UserDataServices>().List())
                    .Select(u => new Choice<int?>(u.Id, u.Name)));
                CmbUser.ItemsSource = users;
                CmbUser.SelectedIndex = 0;
            }
            if (_pendingReport is { } pending)
            {
                _pendingReport = null;
                await ShowReport(pending.Kind, pending.From, pending.To, pending.Product);
            }
        };
    }

    private ReportKind Kind => (ReportKind)(CmbReport.SelectedValue ?? ReportKind.Sales);

    private void Report_Changed(object sender, SelectionChangedEventArgs e)
    {
        var k = Kind;
        _allStatementMovements = false;
        var isDocs = DocTypes.ContainsKey(k);
        FFrom.Visibility = FTo.Visibility = k is ReportKind.Stock or ReportKind.TrialBalance or ReportKind.StockAlerts or ReportKind.InstallmentsLate
            or ReportKind.DebtAging ? Visibility.Collapsed : Visibility.Visible;
        FAccount.Visibility = isDocs || k is ReportKind.Statement or ReportKind.InstallmentsLate or ReportKind.InstallmentsDue
            ? Visibility.Visible : Visibility.Collapsed;
        FStatementNote.Visibility = k == ReportKind.Statement ? Visibility.Visible : Visibility.Collapsed;
        FCurrency.Visibility = Visibility.Collapsed;
        FProduct.Visibility = k is ReportKind.ItemMovement or ReportKind.ProductStatement ? Visibility.Visible : Visibility.Collapsed;
        FWarehouse.Visibility = k is ReportKind.Stock or ReportKind.ItemMovement or ReportKind.ProductStatement ? Visibility.Visible : Visibility.Collapsed;
        FBy.Visibility = k is ReportKind.Profit or ReportKind.SalesSummary or ReportKind.PeriodProfit ? Visibility.Visible : Visibility.Collapsed;
        // One "grouped by" field: profit groups by invoice, customer, product, warehouse or company; sales by day, month, user, customer or product.
        if (k == ReportKind.Profit && CmbBy.SelectedValue is not ProfitBy)
        {
            CmbBy.ItemsSource = EnumText.Items<ProfitBy>();
            CmbBy.SelectedValue = ProfitBy.Invoice;
        }
        else if (k == ReportKind.SalesSummary && CmbBy.SelectedValue is not SalesBy)
        {
            CmbBy.ItemsSource = EnumText.Items<SalesBy>();
            CmbBy.SelectedValue = SalesBy.Day;
        }
        else if (k == ReportKind.PeriodProfit && CmbBy.SelectedValue is not PeriodBy)
        {
            CmbBy.ItemsSource = EnumText.Items<PeriodBy>();
            CmbBy.SelectedValue = PeriodBy.Month;
        }
        // Stagnant: no sale since the "from" date, so it has no end date.
        if (k == ReportKind.Stagnant) FTo.Visibility = Visibility.Collapsed;
        FPeriods.Visibility = FTo.Visibility;
        // Vouchers have no lines, so the detailed view would be the same list.
        FDetailed.Visibility = isDocs && !DocumentService.IsVoucher(DocTypes[k]) && DocTypes[k] != DocumentType.AccountTransfer
            ? Visibility.Visible : Visibility.Collapsed;
        FUser.Visibility = k == ReportKind.Audit ? Visibility.Visible : Visibility.Collapsed;
        BtnRefresh.Visibility = k == ReportKind.Statement ? Visibility.Collapsed : Visibility.Visible;
        BtnStatementAll.Visibility = k == ReportKind.Statement ? Visibility.Visible : Visibility.Collapsed;
        BtnStatementPeriod.Visibility = k == ReportKind.Statement ? Visibility.Visible : Visibility.Collapsed;
        ShowRows(null, k == ReportKind.Statement ? Lang.Rep_PressStatement
            : FFrom.Visibility == Visibility.Visible ? Lang.Rep_PressRefresh : Lang.Rep_PressRefreshOnly);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshReports(false);
    }

    /// <summary>Switching between the general and the detailed list shows the other view at once, if a list already shows.</summary>
    private async void Detailed_Changed(object sender, RoutedEventArgs e)
    {
        if (_initialized && _rows is List<DocReportRow>) await RefreshReports(false);
    }

    /// <summary>The heading of a document's lines in a detailed list: its type, number, date, party and net.</summary>
    private static GroupStyle DocumentGroupStyle()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding { Converter = new DocGroupText() });
        text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        text.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");
        var band = new FrameworkElementFactory(typeof(Border));
        band.SetResourceReference(Border.BackgroundProperty, "Surface.Alt");
        band.SetResourceReference(Border.BorderBrushProperty, "Border");
        band.SetValue(Border.BorderThicknessProperty, new Thickness(0, 1, 0, 1));
        band.SetValue(Border.PaddingProperty, new Thickness(12, 7, 12, 7));
        band.AppendChild(text);
        return new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = band } };
    }

    private sealed class DocGroupText : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is not CollectionViewGroup { Items.Count: > 0 } g || g.Items[0] is not DocReportRow r) return "";
            var net = g.Items.OfType<DocReportRow>().Sum(x => x.Net);
            return string.Format(Lang.Rep_DocGroup, EnumText.For(r.Type) + (r.IsReversal ? " " + Lang.Rep_ReversalTag : ""),
                r.Number, r.Date.ToString("yyyy/MM/dd", AppCulture.Culture), r.Account ?? "",
                AppCulture.FormatMoney(net, r.Currency) + " " + EnumText.For(r.Currency));
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    /// <summary>A quick period: sets "from" and "to" (the week starts on Saturday) and runs the report over it.</summary>
    private async void Period_Click(object sender, RoutedEventArgs e)
    {
        var today = DateTime.Today;
        var month = new DateTime(today.Year, today.Month, 1);
        (DateTime From, DateTime To) period = (sender as FrameworkElement)?.Tag switch
        {
            "yesterday" => (today.AddDays(-1), today.AddDays(-1)),
            "week" => (today.AddDays(-(((int)today.DayOfWeek + 1) % 7)), today),
            "month" => (month, today),
            "last-month" => (month.AddMonths(-1), month.AddDays(-1)),
            "year" => (new DateTime(today.Year, 1, 1), today),
            _ => (today, today),
        };
        DpFrom.SelectedDate = period.From;
        DpTo.SelectedDate = period.To;
        await RefreshReports(false);
    }

    /// <summary>The document a report row stands for: its type and id, when the row has them.</summary>
    private (DocumentType Type, int Id)? DocumentOf(object? row)
    {
        if (row is null) return null;
        var t = row.GetType();
        if (t.GetProperty("DocumentId")?.GetValue(row) is not int id || id <= 0) return null;
        // A losing sale names no type: it is a sale line.
        if (t.GetProperty("Type")?.GetValue(row) is DocumentType type) return (type, id);
        return row is LosingRow ? (DocumentType.Sale, id) : null;
    }

    private async Task OpenRow(object? row)
    {
        if (DocumentOf(row) is { } doc) await SD.Main!.OpenDocument(doc.Type, doc.Id);
    }

    private async void Result_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Only a double click on a row (not on a header or the scroll bar) opens its document.
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(ResultGrid, source) is DataGridRow row)
            await OpenRow(row.Item);
    }

    private async void Result_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || ResultGrid.SelectedItem is null) return;
        e.Handled = true;
        await OpenRow(ResultGrid.SelectedItem);
    }

    private async void StatementAll_Click(object sender, RoutedEventArgs e)
    {
        await RefreshReports(true);
    }

    private async void StatementPeriod_Click(object sender, RoutedEventArgs e)
    {
        await RefreshReports(false);
    }

    private async Task RefreshReports(bool allStatementMovements)
    {
        _allStatementMovements = allStatementMovements && Kind == ReportKind.Statement;
        var from = DateOnly.FromDateTime(DpFrom.SelectedDate ?? DateTime.Today);
        var to = DateOnly.FromDateTime(DpTo.SelectedDate ?? DateTime.Today); // "to" includes the whole day: documents are dated by day
        var account = CmbAccount.SelectedValue as int?;
        var k = Kind;
        _statementAccount = k == ReportKind.Statement ? CmbAccount.SelectedItem as AccountChoice : null;
        if (k == ReportKind.Statement && !allStatementMovements && from > to)
        {
            SD.Notify(Lang.Rep_InvalidPeriod, NotifyKind.Error);
            return;
        }
        _detailedShown = ChkDetailed.IsChecked == true;
        IList rows = k switch
        {
            _ when DocTypes.TryGetValue(k, out var t) => await _svc.Documents(t, from, to, account, ChkDetailed.IsChecked == true),
            ReportKind.Profit => await _svc.Profit(CmbBy.SelectedValue as ProfitBy? ?? ProfitBy.Invoice, from, to),
            ReportKind.SalesSummary => await SalesRows(from, to),
            ReportKind.BestSellers => await _svc.BestSellers(from, to),
            ReportKind.Stagnant => await _svc.Stagnant(from),
            ReportKind.LosingSales => await _svc.LosingSales(from, to),
            ReportKind.Statement when account is not null => await _svc.StatementBothCurrencies(account.Value,
                allStatementMovements ? null : from, allStatementMovements ? null : to),
            ReportKind.Stock => await _svc.Stock(CmbWarehouse.SelectedValue as int?),
            ReportKind.ItemMovement when CmbProduct.SelectedValue is int p => await _svc.ItemMovement(p, from, to, CmbWarehouse.SelectedValue as int?),
            ReportKind.ProductStatement when CmbProduct.SelectedValue is int p
                => (_productStatement = await _svc.ProductStatement(p, from, to, CmbWarehouse.SelectedValue as int?))?.Rows ?? new List<MovementRow>(),
            ReportKind.PeriodProfit => await _svc.PeriodProfit(_periodShownBy = CmbBy.SelectedValue as PeriodBy? ?? PeriodBy.Month, from, to),
            ReportKind.TrialBalance => await _svc.TrialBalance(),
            ReportKind.DebtAging => await _svc.DebtAging(DateOnly.FromDateTime(DateTime.Today)),
            ReportKind.StockAlerts => await _svc.StockAlerts(),
            ReportKind.CashBoxDay when from <= to => await _svc.CashBoxDay(from, to),
            ReportKind.CashCounts when from <= to => await SD.Get<CashCountService>().Counts(from, to),
            // Late: still open and past their date. Due: every installment dated in the period, paid or not.
            ReportKind.InstallmentsLate => await SD.Get<InstallmentService>().Dues(account, onlyOpen: true,
                dueUntil: DateOnly.FromDateTime(DateTime.Today).AddDays(-1)),
            ReportKind.InstallmentsDue => (await SD.Get<InstallmentService>().Dues(account, dueUntil: to))
                .Where(d => d.DueDate >= from).ToList(),
            ReportKind.Audit => await _svc.Audit(from, to, CmbUser.SelectedValue as int?),
            _ => new List<object>(),
        };
        if (k != ReportKind.ProductStatement) _productStatement = null;
        if (rows.Count == 0 && k is ReportKind.Statement or ReportKind.ItemMovement or ReportKind.ProductStatement
            && (account is null && k == ReportKind.Statement || CmbProduct.SelectedValue is null && k is ReportKind.ItemMovement or ReportKind.ProductStatement))
        {
            ShowRows(null, Lang.Rep_ChooseFilter);
            return;
        }
        ShowRows(rows, Lang.Rep_NoResults);
    }

    private SalesBy _salesShownBy;

    private async Task<IList> SalesRows(DateOnly from, DateOnly to)
    {
        _salesShownBy = CmbBy.SelectedValue as SalesBy? ?? SalesBy.Day;
        return await _svc.Sales(_salesShownBy, from, to);
    }

    private void ShowRows(IList? rows, string emptyText)
    {
        _rows = rows;
        ResultGrid.GroupStyle.Clear();
        // A detailed list: the lines of each document under one heading (its type, number, date, party and net)
        // instead of repeating those on every line.
        if (_detailedShown && rows is List<DocReportRow> { Count: > 0 } detailed)
        {
            CollectionViewSource.GetDefaultView(detailed).GroupDescriptions.Add(new PropertyGroupDescription(nameof(DocReportRow.DocumentId)));
            ResultGrid.GroupStyle.Add(DocumentGroupStyle());
        }
        ResultGrid.ItemsSource = rows;
        TxtOpenHint.Visibility = rows?.Cast<object>().Take(1).Any(r => DocumentOf(r) is not null) == true ? Visibility.Visible : Visibility.Collapsed;
        // Before a report runs the table has no columns: its header would be an empty grey bar above the hint.
        if (rows is null) ResultGrid.HeadersVisibility = DataGridHeadersVisibility.None;
        else ResultGrid.ClearValue(DataGrid.HeadersVisibilityProperty);
        var empty = rows is null || rows.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TxtEmpty.Text = emptyText;
        ShowProductHeader(rows is null ? null : _productStatement);
        var statementRows = rows?.Cast<object>().OfType<StatementReportRow>().ToList();
        if (statementRows is { Count: > 0 })
        {
            ShowStatementHeader(statementRows);
            ApplyTypeSummary();
            StatementSummaryGrid.ItemsSource = statementRows.Where(r => r.Type is not null)
                .GroupBy(r => r.Type!.Value)
                .OrderBy(g => EnumText.For(g.Key))
                .Select(g => new StatementSummaryRow(EnumText.For(g.Key), g.Count(),
                    g.Sum(r => r.DebitIqd + r.CreditIqd), g.Sum(r => r.DebitUsd + r.CreditUsd)))
                .ToList();
            var opening = statementRows[0];
            var closing = statementRows[^1];
            SetStatementBalance(TxtOpeningIqd, TxtOpeningIqdStatus, opening.BalanceIqd, Currency.IQD);
            SetStatementBalance(TxtOpeningUsd, TxtOpeningUsdStatus, opening.BalanceUsd, Currency.USD);
            SetStatementBalance(TxtClosingIqd, TxtClosingIqdStatus, closing.BalanceIqd, Currency.IQD);
            SetStatementBalance(TxtClosingUsd, TxtClosingUsdStatus, closing.BalanceUsd, Currency.USD);
            TxtTotals.Text = "";
        }
        else
        {
            StatementHeader.Visibility = Visibility.Collapsed;
            StatementSummaryGrid.ItemsSource = null;
            ApplyTypeSummary();
            TxtTotals.Text = rows is null ? "" : Totals(rows);
        }
    }

    private bool IsCashBoxStatement => _statementAccount?.Kind == AccountKind.CashBox;

    /// <summary>The product statement's figures: quantities in the product's base unit, money in dinars; costs only when shown.</summary>
    private List<ReportFigure> ProductFigures(ProductStatementData s)
    {
        string Qty(decimal q) => AppCulture.FormatQuantity(q) + (s.Unit is { Length: > 0 } u ? " " + u : "");
        string Money(decimal v) => AppCulture.FormatMoney(v, Currency.IQD);
        var figures = new List<ReportFigure>
        {
            new(Lang.Rep_ProductOpening, Qty(s.Opening)), new(Lang.Col_In, Qty(s.In)), new(Lang.Col_Out, Qty(s.Out)),
            new(Lang.Rep_ProductClosing, Qty(s.Closing)), new(Lang.Rep_ProductSold, Qty(s.SoldQuantity)), new(Lang.Col_NetSales, Money(s.NetSales)),
        };
        if (s.AverageCost is { } avg) figures.Add(new(Lang.Rep_ProductAverageCost, Money(avg)));
        if (s.StockValue is { } value) figures.Add(new(Lang.Rep_ProductStockValue, Money(value)));
        if (s.Profit is { } profit) figures.Add(new(Lang.Rep_ProductProfit, Money(profit)));
        return figures;
    }

    private void ShowProductHeader(ProductStatementData? s)
    {
        ProductHeader.Visibility = s is null ? Visibility.Collapsed : Visibility.Visible;
        if (s is null) { ProductCards.ItemsSource = null; return; }
        TxtProductName.Text = s.Product;
        TxtProductName.ToolTip = s.Product;
        TxtProductPeriod.Text = $"{Lang.Rep_Period}: {PeriodText()}  ·  {string.Format(Lang.Fmt_Count, s.Rows.Count(r => r.DocumentId != 0))}";
        var figures = ProductFigures(s);
        ProductCards.ItemsSource = figures;
        ApplyProductFigures();
    }

    /// <summary>The product statement's figures are folded away: the movements take their room.</summary>
    private bool _productFiguresHidden;

    private void ProductFigures_Click(object sender, RoutedEventArgs e)
    {
        _productFiguresHidden = !_productFiguresHidden;
        ApplyProductFigures();
    }

    private void ApplyProductFigures()
    {
        ProductCards.Visibility = _productFiguresHidden ? Visibility.Collapsed : Visibility.Visible;
        AlRaedSales.Controls.Ui.SetIcon(BtnProductFigures, _productFiguresHidden ? "eye" : "eye-off");
        BtnProductFigures.ToolTip = _productFiguresHidden ? Lang.Rep_ShowFigures : Lang.Rep_HideFigures;
    }

    /// <summary>Whose statement it is, its period and the number of movements, above the movements themselves.</summary>
    private void ShowStatementHeader(List<StatementReportRow> rows)
    {
        StatementHeader.Visibility = Visibility.Visible;
        StatementHeader.DataContext = _statementAccount;
        TxtStatementAccount.Text = _statementAccount?.Text ?? "";
        IcoStatementAccount.Kind = IsCashBoxStatement ? "wallet" : "user";
        TxtStatementPeriod.Text = $"{Lang.Rep_Period}: {PeriodText()}";
        TxtStatementCount.Text = string.Format(Lang.Fmt_Count, rows.Count(r => r.DocumentId != 0));
    }

    private string PeriodText() => _allStatementMovements ? Lang.Rep_AllMovements
        : $"{DpFrom.SelectedDate:yyyy/MM/dd} — {DpTo.SelectedDate:yyyy/MM/dd}";

    private void TypeSummary_Changed(object sender, RoutedEventArgs e) => ApplyTypeSummary();

    /// <summary>With the switch on, the per-type summary shows in the movements' place; off, the movements come back.</summary>
    private void ApplyTypeSummary()
    {
        var summary = ChkTypeSummary.IsChecked == true && StatementHeader.Visibility == Visibility.Visible;
        StatementSummaryGrid.Visibility = summary ? Visibility.Visible : Visibility.Collapsed;
        ResultGrid.Visibility = summary ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A cash box reads as money on hand or a shortage; other accounts as debit (owed to us) or credit (we owe).</summary>
    private string BalanceStatus(decimal balance) => IsCashBoxStatement
        ? balance >= 0 ? Lang.Rep_CashOnHand : Lang.Rep_CashShortage
        : balance >= 0 ? Lang.Rep_DebitBalance : Lang.Rep_CreditBalance;

    private void SetStatementBalance(TextBlock value, TextBlock status, decimal balance, Currency currency)
    {
        value.Text = AppCulture.FormatMoney(Math.Abs(balance), currency);
        status.Text = BalanceStatus(balance);
        status.Foreground = (System.Windows.Media.Brush)FindResource(balance >= 0 ? "Text.Secondary" : "Danger");
    }

    /// <summary>Totals by currency of the main amount column(s).</summary>
    private static string Totals(IList rows)
    {
        if (rows.Count == 0) return "";
        var type = rows[0]!.GetType();
        if (type == typeof(StatementReportRow))
        {
            var closing = (StatementReportRow)rows[^1]!;
            return $"{EnumText.For(Currency.IQD)}: {AppCulture.FormatMoney(closing.BalanceIqd, Currency.IQD)}    "
                   + $"{EnumText.For(Currency.USD)}: {AppCulture.FormatMoney(closing.BalanceUsd, Currency.USD)}";
        }
        // A product's movements: their running quantity ends at the closing balance (it does not add up).
        if (type == typeof(MovementRow))
            return $"{Lang.Rep_ClosingBalance}: {AppCulture.FormatQuantity(((MovementRow)rows[^1]!).Balance)}    "
                   + string.Format(Lang.Fmt_Count, rows.Cast<MovementRow>().Count(r => r.DocumentId != 0));
        var amount = new[] { "NetProfit", "Net", "Profit", "Value", "Balance", "Difference", "Remaining", "Closing" }.Select(type.GetProperty).FirstOrDefault(p => p is not null);
        if (amount is null) return string.Format(Lang.Fmt_Count, rows.Count);
        var currency = type.GetProperty("Currency");
        if (amount.Name == "Balance" && type.Name == "StatementRow")
            return $"{Lang.Rep_ClosingBalance}: {((decimal)amount.GetValue(rows[^1])!).ToString("#,0.##", AppCulture.Culture)}";
        var groups = rows.Cast<object>().GroupBy(r => currency?.GetValue(r) as Currency? ?? Currency.IQD);
        return string.Join("    ", groups.Select(g =>
            $"{EnumText.For(g.Key)}: {g.Sum(r => (decimal?)amount.GetValue(r) ?? 0).ToString("#,0.##", AppCulture.Culture)}"))
            + "    " + string.Format(Lang.Fmt_Count, rows.Count);
    }

    /// <summary>Column headers from Lang ("Col_&lt;Property&gt;"), ids hidden, numbers left-to-right, enums and booleans as text.</summary>
    private void Grid_AutoGeneratingColumn(object? sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        var name = e.PropertyName;
        if (name is "Id" or "DocumentId" or "AccountId" or "ProductId" or "UserId" or "IsReversal" || name.EndsWith("Id"))
        {
            e.Cancel = true;
            return;
        }
        // A general list has no product, quantity or price; a detailed one has no payment per line.
        if (sender is DataGrid { ItemsSource: List<DocReportRow> }
            && (_detailedShown ? name is "Paid" : name is "Product" or "Quantity" or "Price"))
        {
            e.Cancel = true;
            return;
        }
        // Base quantities of different products do not add up: the quantity shows only when sales are grouped by product.
        if (sender is DataGrid { ItemsSource: List<SalesRow> } && name == "Quantity" && _salesShownBy != SalesBy.Product)
        {
            e.Cancel = true;
            return;
        }
        // Without CostProfit.View the stagnant stock has no value.
        if (sender is DataGrid { ItemsSource: List<StagnantRow> } && name == "Value" && !SD.User.Has(Permissions.CostProfitView))
        {
            e.Cancel = true;
            return;
        }
        e.Column.Header = Lang.ResourceManager.GetString("Col_" + name, Lang.Culture) ?? name;
        // The sales grouping names its own key column (the day, the month, the user...).
        if (name == "Key" && sender is DataGrid { ItemsSource: List<SalesRow> })
            e.Column.Header = EnumText.For(_salesShownBy);
        if (name == "Key" && sender is DataGrid { ItemsSource: List<PeriodProfitRow> })
            e.Column.Header = EnumText.For(_periodShownBy);
        if (e.PropertyType == typeof(string) && sender is DataGrid { ItemsSource: List<StatementReportRow> })
        {
            // In a statement the note column holds the line state (opening, reversal), beside the document's own text.
            if (name == "Note") e.Column.Header = Lang.Col_LineState;
        }
        if (IsCashBoxStatement && name is "DebitIqd" or "CreditIqd" or "DebitUsd" or "CreditUsd")
            e.Column.Header = Lang.ResourceManager.GetString("Col_Cash" + name, Lang.Culture) ?? e.Column.Header;
        var t = Nullable.GetUnderlyingType(e.PropertyType) ?? e.PropertyType;
        // A plain enum gets a combo box column, which shows the raw name: show its text instead.
        if (t.IsEnum && e.Column is not DataGridTextColumn)
            e.Column = new DataGridTextColumn { Header = e.Column.Header, Binding = new Binding(name), IsReadOnly = true };
        // In a detailed list the document's own columns are in each group's heading; they stay in the export.
        if (sender is DataGrid { ItemsSource: List<DocReportRow> } && _detailedShown && name is "Type" or "Number" or "Date" or "Account" or "Currency")
            e.Column.Visibility = Visibility.Collapsed;
        // A statement has twelve columns: fixed widths that fit the page at the default window size, so the last
        // balance is not cut off (star widths wrapped the date and still overflowed). A narrower window scrolls.
        if (sender is DataGrid { ItemsSource: List<StatementReportRow> })
            e.Column.Width = name switch
            {
                "Date" => 104,
                "Type" => 95,
                "Number" => 58,
                "Counterparty" => 100,
                "Note" => 104,
                "Description" => 90,
                "BalanceIqd" or "BalanceUsd" => 90,
                _ => 80,
            };
        if (e.Column is not DataGridTextColumn col || col.Binding is not Binding b) return;
        // A new plan's value is worded ("4 installments, 120,000 financed"); the other values are single numbers.
        if (sender is DataGrid { ItemsSource: List<AuditRow> } && name is "Before" or "After")
            col.Binding = b = new Binding { Converter = new AuditValueText(name == "After") };
        if (t == typeof(decimal))
        {
            b.StringFormat = "{0:#,0.####}";
            col.ElementStyle = (Style)FindResource("Grid.Text.Ltr");
        }
        else if (t == typeof(DateOnly) || t == typeof(DateTime))
        {
            b.StringFormat = t == typeof(DateTime) ? "yyyy/MM/dd HH:mm" : "yyyy/MM/dd";
            col.ElementStyle = (Style)FindResource("Grid.Text.Ltr");
        }
        else if (t.IsEnum) b.Converter = (IValueConverter)FindResource("EnumText");
        else if (t == typeof(bool)) b.Converter = (IValueConverter)FindResource("BoolText");
        if (name is "Note" && b is not null) b.Converter = new NoteText();
    }

    /// <summary>
    /// An audit row's before or after value in words: a new plan as a sentence, and a definition change as its
    /// "Field=value" lines with the field names, enum values, flags and permissions in Arabic.
    /// </summary>
    private sealed class AuditValueText(bool after) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is not AuditRow row) return "";
            var text = after ? row.After : row.Before;
            if (string.IsNullOrEmpty(text)) return "";
            if (row.Action == AuditAction.PlanCreate)
                return text.Split(" x ") is [var count, var amount] ? string.Format(Lang.Audit_PlanText, count, amount) : text;
            if (row.Entity is null && row.Action != AuditAction.DeleteDraft) return text;
            return string.Join(Lang.Audit_FieldSeparator, text.Split('\n').Select(Field));
        }

        private static string Field(string line)
        {
            var i = line.IndexOf('=');
            if (i < 0) return line;
            var (name, v) = (line[..i], line[(i + 1)..]);
            var label = Lang.ResourceManager.GetString("Field_" + name, Lang.Culture)
                        ?? Lang.ResourceManager.GetString("Col_" + name, Lang.Culture) ?? name;
            if (name == "Password") return Lang.Audit_PasswordChanged;
            if (name == "Permissions")
                return label + ": " + string.Join(Lang.Audit_ListSeparator, v.Split(',').Select(Admin.PageRoles.PermissionText));
            return $"{label}: {ValueText(v)}";
        }

        private static string ValueText(string v)
        {
            if (v == "true") return Lang.Yes;
            if (v == "false") return Lang.No;
            if (v.Length == 0) return Lang.Audit_Empty;
            var dot = v.IndexOf('.');
            if (dot > 0 && char.IsLetter(v[0]) && Lang.ResourceManager.GetString($"Enum_{v[..dot]}_{v[(dot + 1)..]}", Lang.Culture) is { } en)
                return en;
            return decimal.TryParse(v, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d)
                ? d.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture) : v;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class NoteText : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            (value as string) switch { "opening" => Lang.Rep_Opening, "reversal" => Lang.Doc_StatusReversed, var s => s ?? "" };
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>
    /// What the export bar prints or saves: the grid on screen (the document-type summary when it shows), titled with the
    /// report and its period; a statement adds its account and the opening and closing balances, other reports their totals.
    /// </summary>
    private ExportTable? ScreenTable()
    {
        if (_rows is null || _rows.Count == 0) return null;
        var period = Kind == ReportKind.Statement && _allStatementMovements ? Lang.Rep_AllMovements
            : Kind == ReportKind.Stagnant ? string.Format(Lang.Rep_NoSaleSince, $"{DpFrom.SelectedDate:yyyy/MM/dd}")
            : FFrom.Visibility == Visibility.Visible ? $"{DpFrom.SelectedDate:yyyy/MM/dd} — {DpTo.SelectedDate:yyyy/MM/dd}"
            : $"{DateTime.Today:yyyy/MM/dd}";
        var subtitle = Kind == ReportKind.Statement
            ? $"{Lang.Lbl_Account}: {_statementAccount?.Text} ({_statementAccount?.KindText}) — {period}"
              + (TxtStatementNote.Text.Length > 0 ? $" — {Lang.Rep_Note}: {TxtStatementNote.Text}" : "")
            : period;
        var summary = new List<(string, string)>();
        if (Kind == ReportKind.Statement && _rows is List<StatementReportRow> statementRows && statementRows.Count > 0)
        {
            var opening = statementRows[0];
            var closing = statementRows[^1];
            string Balance(decimal value, Currency currency) => $"{AppCulture.FormatMoney(Math.Abs(value), currency)} — " + BalanceStatus(value);
            summary.Add((Lang.Rep_OpeningIqd, Balance(opening.BalanceIqd, Currency.IQD)));
            summary.Add((Lang.Rep_OpeningUsd, Balance(opening.BalanceUsd, Currency.USD)));
            summary.Add((Lang.Rep_ClosingIqd, Balance(closing.BalanceIqd, Currency.IQD)));
            summary.Add((Lang.Rep_ClosingUsd, Balance(closing.BalanceUsd, Currency.USD)));
        }
        else if (Kind == ReportKind.ProductStatement && _productStatement is { } product)
        {
            subtitle = $"{product.Product}  {period}";
            summary.AddRange(ProductFigures(product).Select(f => (f.Label, f.Value)));
        }
        else if (TxtTotals.Text.Length > 0) summary.Add((Lang.Export_Totals, TxtTotals.Text));
        var grid = StatementSummaryGrid.Visibility == Visibility.Visible ? StatementSummaryGrid : ResultGrid;
        // A file has no group headings: the document columns of a detailed list go back in for it.
        var hidden = _detailedShown && grid == ResultGrid && _rows is List<DocReportRow>
            ? grid.Columns.Where(c => c.Visibility != Visibility.Visible).ToList() : [];
        foreach (var c in hidden) c.Visibility = Visibility.Visible;
        try { return Exporter.FromGrid(grid, EnumText.For(Kind), subtitle, summary); }
        finally { foreach (var c in hidden) c.Visibility = Visibility.Collapsed; }
    }
}
