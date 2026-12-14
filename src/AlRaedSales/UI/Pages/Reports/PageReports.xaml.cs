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
    AccountOpenings, AccountTransfers, StockAlerts, InstallmentsLate, InstallmentsDue, CashBoxDay,
}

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
    private ReportKind? _pendingReport;

    /// <summary>Selects a report of this page and runs it (for links from other screens, such as the home alerts).</summary>
    public async Task ShowReport(ReportKind kind)
    {
        if (!_initialized || CmbWarehouse.ItemsSource is null) { _pendingReport = kind; return; }
        CmbReport.SelectedValue = kind;
        if (Kind == kind) await RefreshReports(false);
    }

    /// <summary>Cash boxes first (the main box on top), then customers, suppliers, expenses and system accounts.</summary>
    private static int KindOrder(AccountKind k) => k switch
    {
        AccountKind.CashBox => 0, AccountKind.Customer => 1, AccountKind.Supplier => 2, AccountKind.Expense => 3, _ => 4,
    };

    private static readonly Dictionary<ReportKind, DocumentType> DocTypes = new()
    {
        [ReportKind.Sales] = DocumentType.Sale, [ReportKind.Purchases] = DocumentType.Purchase, [ReportKind.SaleReturns] = DocumentType.SaleReturn,
        [ReportKind.PurchaseReturns] = DocumentType.PurchaseReturn, [ReportKind.Quotations] = DocumentType.Quotation,
        [ReportKind.StockIn] = DocumentType.StockIn, [ReportKind.StockOut] = DocumentType.StockOut, [ReportKind.Transfers] = DocumentType.Transfer,
        [ReportKind.Damages] = DocumentType.Damage, [ReportKind.Adjustments] = DocumentType.StockAdjustment,
        [ReportKind.Receipts] = DocumentType.Receipt, [ReportKind.Payments] = DocumentType.Payment, [ReportKind.Expenses] = DocumentType.Expense,
        [ReportKind.AccountOpenings] = DocumentType.AccountOpening, [ReportKind.AccountTransfers] = DocumentType.AccountTransfer,
    };

    public PageReports(string group)
    {
        InitializeComponent();
        var kinds = group switch
        {
            "lists" => new[] { ReportKind.Sales, ReportKind.Purchases, ReportKind.SaleReturns, ReportKind.PurchaseReturns, ReportKind.Quotations,
                ReportKind.Receipts, ReportKind.Payments, ReportKind.Expenses, ReportKind.AccountOpenings, ReportKind.AccountTransfers },
            // The logs under each menu open on their own documents first.
            "sales-log" => [ReportKind.Sales, ReportKind.SaleReturns, ReportKind.Quotations],
            "purchases-log" => [ReportKind.Purchases, ReportKind.PurchaseReturns],
            "vouchers-log" => [ReportKind.Receipts, ReportKind.Payments, ReportKind.Expenses, ReportKind.AccountOpenings, ReportKind.AccountTransfers],
            "stock-log" => [ReportKind.ItemMovement, ReportKind.Stock, ReportKind.StockAlerts, ReportKind.StockIn, ReportKind.StockOut, ReportKind.Transfers, ReportKind.Damages, ReportKind.Adjustments],
            "profit" => [ReportKind.Profit, ReportKind.LosingSales],
            "stock" => [ReportKind.Stock, ReportKind.StockAlerts, ReportKind.ItemMovement, ReportKind.StockIn, ReportKind.StockOut, ReportKind.Transfers, ReportKind.Damages, ReportKind.Adjustments],
            "accounts" => [ReportKind.Statement, ReportKind.CashBoxDay, ReportKind.TrialBalance],
            "installments" => [ReportKind.InstallmentsLate, ReportKind.InstallmentsDue],
            _ => [ReportKind.Audit],
        };
        TxtTitle.Text = group switch
        {
            "lists" => Lang.Nav_RepLists, "sales-log" or "purchases-log" => Lang.Nav_PreviousLists, "vouchers-log" => Lang.Nav_VouchersLog,
            "stock-log" => Lang.Nav_StockLog, "installments" => Lang.Nav_RepInstallments, "profit" => Lang.Nav_RepProfit, "stock" => Lang.Nav_RepStock, "accounts" => Lang.Nav_RepAccounts,
            _ => Lang.Nav_Audit,
        };
        TxtSubtitle.Text = Lang.Rep_Sub;
        CmbReport.ItemsSource = kinds.Select(k => new Choice<ReportKind>(k, EnumText.For(k))).ToList();
        CmbBy.ItemsSource = EnumText.Items<ProfitBy>();
        CmbBy.SelectedValue = ProfitBy.Invoice;
        DpFrom.SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        DpTo.SelectedDate = DateTime.Today;
        BtnExport.Visibility = SD.User.Has(Permissions.Export) ? Visibility.Visible : Visibility.Collapsed;
        BtnPrint.Visibility = SD.User.Has(Permissions.Print) ? Visibility.Visible : Visibility.Collapsed;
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
                await ShowReport(pending);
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
            ? Visibility.Collapsed : Visibility.Visible;
        FAccount.Visibility = isDocs || k is ReportKind.Statement or ReportKind.InstallmentsLate or ReportKind.InstallmentsDue
            ? Visibility.Visible : Visibility.Collapsed;
        FStatementNote.Visibility = k == ReportKind.Statement ? Visibility.Visible : Visibility.Collapsed;
        FCurrency.Visibility = Visibility.Collapsed;
        FProduct.Visibility = k == ReportKind.ItemMovement ? Visibility.Visible : Visibility.Collapsed;
        FWarehouse.Visibility = k is ReportKind.Stock or ReportKind.ItemMovement ? Visibility.Visible : Visibility.Collapsed;
        FBy.Visibility = k == ReportKind.Profit ? Visibility.Visible : Visibility.Collapsed;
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
            ReportKind.Profit => await _svc.Profit((ProfitBy)(CmbBy.SelectedValue ?? ProfitBy.Invoice), from, to),
            ReportKind.LosingSales => await _svc.LosingSales(from, to),
            ReportKind.Statement when account is not null => await _svc.StatementBothCurrencies(account.Value,
                allStatementMovements ? null : from, allStatementMovements ? null : to),
            ReportKind.Stock => await _svc.Stock(CmbWarehouse.SelectedValue as int?),
            ReportKind.ItemMovement when CmbProduct.SelectedValue is int p => await _svc.ItemMovement(p, from, to, CmbWarehouse.SelectedValue as int?),
            ReportKind.TrialBalance => await _svc.TrialBalance(),
            ReportKind.StockAlerts => await _svc.StockAlerts(),
            ReportKind.CashBoxDay when from <= to => await _svc.CashBoxDay(from, to),
            // Late: still open and past their date. Due: every installment dated in the period, paid or not.
            ReportKind.InstallmentsLate => await SD.Get<InstallmentService>().Dues(account, onlyOpen: true,
                dueUntil: DateOnly.FromDateTime(DateTime.Today).AddDays(-1)),
            ReportKind.InstallmentsDue => (await SD.Get<InstallmentService>().Dues(account, dueUntil: to))
                .Where(d => d.DueDate >= from).ToList(),
            ReportKind.Audit => await _svc.Audit(from, to, CmbUser.SelectedValue as int?),
            _ => new List<object>(),
        };
        if (rows.Count == 0 && k is ReportKind.Statement or ReportKind.ItemMovement && (account is null && k == ReportKind.Statement || CmbProduct.SelectedValue is null && k == ReportKind.ItemMovement))
        {
            ShowRows(null, Lang.Rep_ChooseFilter);
            return;
        }
        ShowRows(rows, Lang.Rep_NoResults);
    }

    private void ShowRows(IList? rows, string emptyText)
    {
        _rows = rows;
        ResultGrid.ItemsSource = rows;
        var empty = rows is null || rows.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TxtEmpty.Text = emptyText;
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
        var amount = new[] { "Net", "Profit", "Value", "Balance", "Difference", "Remaining", "Closing" }.Select(type.GetProperty).FirstOrDefault(p => p is not null);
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
        e.Column.Header = Lang.ResourceManager.GetString("Col_" + name, Lang.Culture) ?? name;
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
        if (e.Column is not DataGridTextColumn col || col.Binding is not Binding b) return;
        // A new plan's value is worded ("4 installments, 120,000 financed"); the other values are single numbers.
        if (sender is DataGrid { ItemsSource: List<AuditRow> } && name == "After")
            col.Binding = b = new Binding { Converter = new AuditAfterText() };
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

    private sealed class AuditAfterText : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is AuditRow { Action: AuditAction.PlanCreate, After: { } after } && after.Split(" x ") is [var count, var amount]
                ? string.Format(Lang.Audit_PlanText, count, amount)
                : (value as AuditRow)?.After ?? "";
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class NoteText : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            (value as string) switch { "opening" => Lang.Rep_Opening, "reversal" => Lang.Doc_StatusReversed, var s => s ?? "" };
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private (List<string> Headers, List<List<string>> Rows) Table(bool appendStatementBalances = false)
    {
        var cols = ResultGrid.Columns.OfType<DataGridBoundColumn>().ToList();
        var headers = cols.Select(c => c.Header?.ToString() ?? "").ToList();
        var rows = new List<List<string>>();
        foreach (var item in _rows ?? Array.Empty<object>())
        {
            var cells = new List<string>();
            foreach (var c in cols)
            {
                var b = (Binding)c.Binding;
                // A binding to the whole row (no path) gives its converter the row itself.
                var v = string.IsNullOrEmpty(b.Path?.Path) || b.Path.Path == "." ? item : item!.GetType().GetProperty(b.Path.Path)?.GetValue(item);
                if (b.Converter is not null) v = b.Converter.Convert(v!, typeof(string), null!, AppCulture.Culture);
                cells.Add(v switch
                {
                    null => "",
                    decimal d => d.ToString("#,0.####", AppCulture.Culture),
                    DateOnly d => d.ToString("yyyy/MM/dd"),
                    DateTime d => d.ToString("yyyy/MM/dd HH:mm"),
                    _ => v.ToString() ?? "",
                });
            }
            rows.Add(cells);
        }
        if (appendStatementBalances && _rows is List<StatementReportRow> statementRows && statementRows.Count > 0)
        {
            var opening = statementRows[0];
            var closing = statementRows[^1];
            var period = _allStatementMovements ? Lang.Rep_AllMovements
                : $"{DpFrom.SelectedDate:yyyy/MM/dd} — {DpTo.SelectedDate:yyyy/MM/dd}";
            rows.Add([]);
            rows.Add([Lang.Lbl_Account, _statementAccount?.Text ?? ""]);
            rows.Add([Lang.Rep_Period, period]);
            rows.Add([Lang.Rep_Note, TxtStatementNote.Text]);
            rows.Add([Lang.Rep_OpeningIqd, AppCulture.FormatMoney(Math.Abs(opening.BalanceIqd), Currency.IQD), BalanceStatus(opening.BalanceIqd)]);
            rows.Add([Lang.Rep_OpeningUsd, AppCulture.FormatMoney(Math.Abs(opening.BalanceUsd), Currency.USD), BalanceStatus(opening.BalanceUsd)]);
            rows.Add([Lang.Rep_ClosingIqd, AppCulture.FormatMoney(Math.Abs(closing.BalanceIqd), Currency.IQD), BalanceStatus(closing.BalanceIqd)]);
            rows.Add([Lang.Rep_ClosingUsd, AppCulture.FormatMoney(Math.Abs(closing.BalanceUsd), Currency.USD), BalanceStatus(closing.BalanceUsd)]);
        }
        return (headers, rows);
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_rows is null || _rows.Count == 0) return;
        var (h, r) = Table();
        var period = Kind == ReportKind.Statement
            ? _allStatementMovements ? Lang.Rep_AllMovements : $"{DpFrom.SelectedDate:yyyy/MM/dd} — {DpTo.SelectedDate:yyyy/MM/dd}"
            : $"{DpFrom.SelectedDate:yyyy/MM/dd} — {DpTo.SelectedDate:yyyy/MM/dd}";
        var details = Kind == ReportKind.Statement
            ? $"{Lang.Lbl_Account}: {_statementAccount?.Text} ({_statementAccount?.KindText}) — {period} — {Lang.Rep_Note}: {TxtStatementNote.Text}"
            : period;
        IEnumerable<(string Label, string Value)>? balances = null;
        if (Kind == ReportKind.Statement && _rows is List<StatementReportRow> statementRows && statementRows.Count > 0)
        {
            var opening = statementRows[0];
            var closing = statementRows[^1];
            string Balance(decimal value, Currency currency) => $"{AppCulture.FormatMoney(Math.Abs(value), currency)} — " + BalanceStatus(value);
            balances =
            [
                (Lang.Rep_OpeningIqd, Balance(opening.BalanceIqd, Currency.IQD)),
                (Lang.Rep_OpeningUsd, Balance(opening.BalanceUsd, Currency.USD)),
                (Lang.Rep_ClosingIqd, Balance(closing.BalanceIqd, Currency.IQD)),
                (Lang.Rep_ClosingUsd, Balance(closing.BalanceUsd, Currency.USD)),
            ];
        }
        Printing.Open(Printing.TableHtml(EnumText.For(Kind), details, h, r, balances));
    }

    /// <summary>Exports the shown rows as CSV (UTF-8 with BOM so Excel reads Arabic); needs the Export permission.</summary>
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_rows is null || _rows.Count == 0 || !SD.User.Has(Permissions.Export)) return;
        var dlg = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"{Kind}-{DateTime.Today:yyyyMMdd}.csv" };
        if (dlg.ShowDialog() != true) return;
        var (h, r) = Table(appendStatementBalances: true);
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", h.Select(Q)));
        foreach (var row in r) sb.AppendLine(string.Join(",", row.Select(Q)));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        SD.Notify(Lang.Rep_Exported, NotifyKind.Success);
    }
}
