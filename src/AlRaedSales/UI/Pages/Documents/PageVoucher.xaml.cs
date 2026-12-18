using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using Domain.Models;
using Domain.Posting;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Documents;

public partial class AllocVm : ObservableObject
{
    public int DocumentId { get; init; }
    public string Caption { get; init; } = "";
    public string DateText { get; init; } = "";
    public decimal Total { get; init; }
    public decimal Remaining { get; init; }
    [ObservableProperty] private string _amount = "";
}

/// <summary>Receipt, payment, expense, account opening, installment discount and account transfer vouchers.</summary>
public partial class PageVoucher : UserControl, IDirtyAware
{
    private readonly DocumentType _type;
    private readonly DocumentService _docs = SD.Get<DocumentService>();
    private readonly ObservableCollection<AllocVm> _allocs = [];
    private Document? _doc;
    private string? _postKey;
    private bool _initialized, _loading;

    public bool IsDirty { get; private set; }
    private bool Editable => _doc is null || _doc.Status == DocumentStatus.Draft;
    private bool Allocates => _type is DocumentType.Receipt or DocumentType.Payment;
    private bool IsTransfer => _type == DocumentType.AccountTransfer;

    // Account transfer balances: [account (0 = from, 1 = to), row (IQD before, IQD after, USD before, USD after)].
    private readonly TextBlock[,] _balanceCells = new TextBlock[2, 4];
    private readonly TextBlock[] _balanceNames = new TextBlock[2];
    private readonly Dictionary<Currency, decimal>?[] _liveBalances = new Dictionary<Currency, decimal>?[2];
    private readonly Dictionary<Currency, (decimal Before, decimal After)>?[] _postedBalances =
        new Dictionary<Currency, (decimal Before, decimal After)>?[2];

    public PageVoucher(DocumentType type)
    {
        InitializeComponent();
        _type = type;
        TxtTitle.Text = EnumText.For(type);
        TxtSubtitle.Text = Lang.ResourceManager.GetString("DocSub_" + type, Lang.Culture) ?? "";
        FAccount.Label = type switch
        {
            DocumentType.Receipt => Lang.Vch_From,
            DocumentType.Payment => Lang.Vch_To,
            DocumentType.Expense => Lang.Vch_ExpenseAccount,
            DocumentType.Income => Lang.Vch_RevenueAccount,
            _ => Lang.Lbl_Account,
        };
        FAmount.Label = type == DocumentType.AccountOpening ? Lang.Vch_OpeningAmount : Lang.Lbl_Amount;
        FCashBox.Visibility = type is DocumentType.AccountOpening or DocumentType.InstallmentDiscount ? Visibility.Collapsed : Visibility.Visible;
        FSource.Visibility = type == DocumentType.InstallmentDiscount ? Visibility.Visible : Visibility.Collapsed;
        if (IsTransfer)
        {
            FAccount.Label = Lang.Vch_FromAccount;
            FAmount.Label = Lang.Lbl_AmountIqd;
            FCashBox.Visibility = FCurrency.Visibility = Visibility.Collapsed;
            FTarget.Visibility = FUsdAmount.Visibility = Visibility.Visible;
            BalanceFooter.Visibility = Visibility.Collapsed;
            BuildTransferBalances();
        }
        ArrangeVoucherHeaderFields();
        if (Allocates)
        {
            AllocationPanel.Visibility = Visibility.Visible;
        }
        else if (IsTransfer)
        {
            AllocationPanel.Visibility = Visibility.Collapsed;
            TransferBalancesPanel.Visibility = Visibility.Visible;
        }
        else
        {
            AllocationPanel.Visibility = Visibility.Collapsed;
            Grid.SetColumn(PreviousDocumentsPanel, 0);
            Grid.SetColumnSpan(PreviousDocumentsPanel, 3);
        }
        CmbCurrency.ItemsSource = EnumText.Items<Currency>();

        AllocGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Vch_Invoice, Binding = new Binding(nameof(AllocVm.Caption)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        AllocGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Lbl_Date, Binding = new Binding(nameof(AllocVm.DateText)), IsReadOnly = true, Width = new DataGridLength(120) });
        AllocGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_Total, Binding = new Binding(nameof(AllocVm.Total)) { StringFormat = "#,0.##" }, IsReadOnly = true,
            Width = new DataGridLength(120), ElementStyle = (Style)FindResource("Grid.Text.Ltr") });
        AllocGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Doc_Remaining, Binding = new Binding(nameof(AllocVm.Remaining)) { StringFormat = "#,0.##" }, IsReadOnly = true,
            Width = new DataGridLength(120), ElementStyle = (Style)FindResource("Grid.Text.Ltr") });
        AllocGrid.Columns.Add(new DataGridTextColumn { Header = Lang.Vch_Allocate, Binding = new Binding(nameof(AllocVm.Amount)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(130), EditingElementStyle = (Style)FindResource("Grid.EditBox.Ltr"), ElementStyle = (Style)FindResource("Grid.Text.Ltr") });
        AllocGrid.ItemsSource = _allocs;
        AllocGrid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(() => { IsDirty = true; ShowAllocated(); });

        PageKeys.Attach(this, () => _ = NewVoucher(), Save);
        InputBindings.Add(new KeyBinding(new RelayCommand(async () => await Post()), Key.F9, ModifierKeys.None));
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            var all = await SD.Get<AccountDataServices>().List(includeInactive: false);
            if (IsTransfer)
            {
                // Any non-system customer, supplier, cash box or expense account; a bound cashier gives only from their own box.
                var transferable = all.Where(a => !a.IsSystem
                    && a.Kind is AccountKind.Customer or AccountKind.Supplier or AccountKind.CashBox or AccountKind.Expense).ToList();
                CmbAccount.ItemsSource = SD.User.CashBoxId is int own && !SD.User.IsAdmin
                    ? transferable.Where(a => a.Id == own).ToList() : transferable;
                CmbTarget.ItemsSource = transferable;
            }
            AccountKind[] kinds = _type switch
            {
                DocumentType.Expense => [AccountKind.Expense],
                DocumentType.Income => [AccountKind.Revenue],
                DocumentType.InstallmentDiscount => [AccountKind.Customer],
                DocumentType.AccountOpening => [AccountKind.Customer, AccountKind.Supplier, AccountKind.CashBox, AccountKind.Expense],
                _ => [AccountKind.Customer, AccountKind.Supplier, AccountKind.Expense],
            };
            if (!IsTransfer) CmbAccount.ItemsSource = all.Where(a => kinds.Contains(a.Kind)).ToList();
            CmbCashBox.ItemsSource = all.Where(a => a.Kind == AccountKind.CashBox && (SD.User.CashBoxId is null || a.Id == SD.User.CashBoxId)).ToList();
            await NewVoucher();
            await LoadHelper();
            _ready = true;
            if (_pendingLoad is { } id) { _pendingLoad = null; await Load(id); }
            if (_pendingPrefill is { } p) { _pendingPrefill = null; await PrefillReceipt(p.Account, p.Sale, p.Amount); }
        };
    }

    private void ArrangeVoucherHeaderFields()
    {
        var fields = VoucherHeaderFields.Children
            .Cast<UIElement>()
            .Where(field => field.Visibility != Visibility.Collapsed)
            .ToList();
        var columns = (fields.Count + 1) / 2;

        VoucherHeaderFields.ColumnDefinitions.Clear();
        for (var i = 0; i < columns; i++)
            VoucherHeaderFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < fields.Count; i++)
        {
            Grid.SetRow(fields[i], i / columns);
            Grid.SetColumn(fields[i], i % columns);
        }
    }

    private bool _ready;
    private int? _pendingLoad;
    private (int Account, int Sale, decimal Amount)? _pendingPrefill;

    private async Task LoadHelper()
    {
        var rows = await _docs.List(_type, take: 200);
        LstDocs.ItemsSource = rows.Select(r => new HelperRow(r.Id, r.Number is null ? Lang.Doc_DraftLabel : $"#{r.Number}",
            $"{r.Date:yyyy/MM/dd}  {r.AccountName}{(r.Status == DocumentStatus.Reversed ? "  · " + Lang.Doc_StatusReversed : "")}", r.Total)).ToList();
    }

    private async Task NewVoucher()
    {
        if (IsDirty && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        _loading = true;
        _doc = null;
        _postKey = null;
        DpDate.SelectedDate = DateTime.Today;
        CmbCurrency.SelectedValue = Currency.IQD;
        CmbAccount.SelectedIndex = IsTransfer && (CmbAccount.ItemsSource as List<Account>)?.Count == 1 ? 0 : -1;
        CmbTarget.SelectedIndex = -1;
        CmbCashBox.SelectedIndex = (CmbCashBox.ItemsSource as List<Account>)?.Count == 1 ? 0 : -1;
        TxtAmount.Text = TxtUsdAmount.Text = TxtNotes.Text = "";
        _allocs.Clear();
        _loading = false;
        ApplyState();
        IsDirty = false;
        await ShowBalance();
    }

    public async Task Load(int id)
    {
        if (!_ready) { _pendingLoad = id; return; }
        var d = await _docs.Get(id);
        if (d is null || d.Type != _type) return;
        _loading = true;
        _doc = d;
        _postKey = null;
        CmbAccount.SelectedValue = d.AccountId;
        CmbTarget.SelectedValue = d.TargetAccountId;
        CmbCashBox.SelectedValue = d.CashBoxId;
        CmbCurrency.SelectedValue = d.Currency;
        DpDate.SelectedDate = d.Date.ToDateTime(TimeOnly.MinValue);
        TxtAmount.Text = AppCulture.FormatInput(d.Amount);
        TxtUsdAmount.Text = IsTransfer ? AppCulture.FormatInput(d.UsdAmount) : "";
        TxtNotes.Text = d.Notes ?? "";
        _loading = false;
        await FillOpenInvoices();
        foreach (var a in d.Applications.GroupBy(a => a.DocumentId))
        {
            var row = _allocs.FirstOrDefault(x => x.DocumentId == a.Key);
            if (row is not null) row.Amount = AppCulture.FormatInput(a.Sum(x => x.Amount));
        }
        ApplyState();
        IsDirty = false;
        ShowAllocated();
        await ShowBalance();
    }

    private void ApplyState()
    {
        var editable = Editable;
        foreach (var c in new Control[] { CmbAccount, CmbTarget, CmbCashBox, CmbCurrency, CmbSource, DpDate, TxtAmount, TxtUsdAmount, TxtNotes })
            c.IsEnabled = editable;
        AllocGrid.IsReadOnly = !editable;
        // Only the actions that work for the voucher as it is show (no disabled buttons left on the bar).
        var posted = _doc?.Status is DocumentStatus.Posted or DocumentStatus.Reversed;
        Show(BtnPost, editable);
        Show(BtnSave, editable);
        Show(BtnDelete, editable && _doc is not null);
        Show(BtnReverse, SD.User.Has(Permissions.PostingCancel) && _doc?.Status == DocumentStatus.Posted && _doc.ReversalOfId is null);
        Show(BtnPrint, posted && SD.User.Has(Permissions.Print));
        Show(BtnPdf, posted && SD.User.Has(Permissions.Export));
        TxtNumber.Text = _doc?.Number is null ? "" : $"#{_doc.Number}";
        var (text, fg, bg) = _doc?.Status switch
        {
            DocumentStatus.Posted => (Lang.Doc_StatusPosted, "Success", "Success.Subtle"),
            DocumentStatus.Reversed => (Lang.Doc_StatusReversed, "Danger", "Danger.Subtle"),
            _ => (_doc is null ? Lang.Doc_StatusNew : Lang.Doc_StatusDraft, "Text.Secondary", "Surface.Hover"),
        };
        TxtStatus.Text = text;
        TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, fg);
        StatusPill.SetResourceReference(Border.BackgroundProperty, bg);
    }

    private async void Account_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _loading) return;
        IsDirty = true;
        await FillOpenInvoices();
        await ShowBalance();
    }

    /// <summary>Open invoices of the account in the voucher's currency, oldest first.</summary>
    private async Task FillOpenInvoices()
    {
        _allocs.Clear();
        if (CmbAccount.SelectedValue is not int acc) return;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        if (_type == DocumentType.InstallmentDiscount)
        {
            var dues = await SD.Get<InstallmentService>().Dues(accountId: acc, onlyOpen: true);
            CmbSource.ItemsSource = dues.GroupBy(d => d.SaleId).Select(g => new Choice<int?>(g.Key, $"#{g.First().SaleNumber}  {g.Sum(x => x.Remaining):#,0}")).ToList();
            CmbSource.SelectedIndex = CmbSource.Items.Count > 0 ? 0 : -1;
            return;
        }
        if (!Allocates) return;
        var invoiceType = _type == DocumentType.Receipt ? DocumentType.Sale : DocumentType.Purchase;
        foreach (var r in await _docs.OpenInvoices(acc, currency, invoiceType))
            _allocs.Add(new AllocVm { DocumentId = r.Id, Caption = $"#{r.Number}", DateText = r.Date.ToString("yyyy/MM/dd"), Total = r.Total, Remaining = r.Remaining });
        ShowAllocated();
    }

    private async Task ShowBalance()
    {
        if (IsTransfer)
        {
            await ShowTransferBalances();
            return;
        }
        TxtBalance.Text = "—";
        if (CmbAccount.SelectedValue is not int acc || !SD.User.Has(Permissions.ReportsView)) return;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var rows = await SD.Get<ReportService>().Statement(acc, currency, today, today);
        TxtBalance.Text = AppCulture.FormatMoney(rows.Last().Balance, currency);
    }

    private void Amount_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        IsDirty = true;
        if (IsTransfer) RenderTransferBalances();
    }

    // ── account transfer balances ────────────────────────────────

    private void BuildTransferBalances()
    {
        var g = TransferBalancesGrid;
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 5; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        TextBlock Cell(int row, int column, string? text, string style)
        {
            var t = new TextBlock { Text = text ?? "", Margin = new Thickness(0, 4, 12, 4), VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(StyleProperty, style);
            Grid.SetRow(t, row);
            Grid.SetColumn(t, column);
            g.Children.Add(t);
            return t;
        }
        for (var a = 0; a < 2; a++)
        {
            var header = new StackPanel { Margin = new Thickness(0, 0, 12, 6) };
            var caption = new TextBlock { Text = a == 0 ? Lang.Vch_FromAccount : Lang.Vch_ToAccount };
            caption.SetResourceReference(StyleProperty, "Text.Caption");
            _balanceNames[a] = new TextBlock { Text = "—", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            _balanceNames[a].SetResourceReference(StyleProperty, "Text.Body");
            header.Children.Add(caption);
            header.Children.Add(_balanceNames[a]);
            Grid.SetColumn(header, a + 1);
            g.Children.Add(header);
        }
        string[] labels =
        [
            $"{Lang.Vch_BalanceBefore} — {EnumText.For(Currency.IQD)}", $"{Lang.Vch_BalanceAfter} — {EnumText.For(Currency.IQD)}",
            $"{Lang.Vch_BalanceBefore} — {EnumText.For(Currency.USD)}", $"{Lang.Vch_BalanceAfter} — {EnumText.For(Currency.USD)}",
        ];
        for (var r = 0; r < 4; r++)
        {
            Cell(r + 1, 0, labels[r], "Text.Label");
            for (var a = 0; a < 2; a++)
            {
                _balanceCells[a, r] = Cell(r + 1, a + 1, "—", "Text.Body");
                _balanceCells[a, r].FontWeight = r % 2 == 1 ? FontWeights.Bold : FontWeights.Normal;
            }
        }
    }

    /// <summary>
    /// Loads both accounts' balances: for a posted (or reversed) voucher, the balances around its own entry;
    /// otherwise the live balances, with the typed amounts applied as the balance after.
    /// </summary>
    private async Task ShowTransferBalances()
    {
        var posted = _doc?.Status is DocumentStatus.Posted or DocumentStatus.Reversed;
        var ids = new[] { CmbAccount.SelectedValue as int?, CmbTarget.SelectedValue as int? };
        for (var a = 0; a < 2; a++)
        {
            _liveBalances[a] = null;
            _postedBalances[a] = null;
            if (ids[a] is not int id) continue;
            if (!posted) _liveBalances[a] = await _docs.AccountBalances(id);
            else if (SD.User.Has(Permissions.ReportsView)) _postedBalances[a] = await _docs.BalancesAround(id, _doc!.Id);
        }
        RenderTransferBalances();
    }

    private void RenderTransferBalances()
    {
        if (!IsTransfer) return;
        static decimal Typed(TextBox box) => AppCulture.TryParseInput(box.Text, out var v) && v > 0 ? v : 0;
        var moved = new Dictionary<Currency, decimal> { [Currency.IQD] = Typed(TxtAmount), [Currency.USD] = Typed(TxtUsdAmount) };
        var accounts = new[] { CmbAccount.SelectedItem as Account, CmbTarget.SelectedItem as Account };
        Currency[] currencies = [Currency.IQD, Currency.USD];
        for (var a = 0; a < 2; a++)
        {
            _balanceNames[a].Text = accounts[a]?.Name ?? "—";
            for (var k = 0; k < 2; k++)
            {
                var c = currencies[k];
                (decimal Before, decimal After)? values = null;
                if (_postedBalances[a] is { } around) values = around[c];
                else if (_liveBalances[a] is { } live)
                {
                    var before = live.GetValueOrDefault(c);
                    // The giving account is credited, the receiving account debited.
                    values = (before, a == 0 ? before - moved[c] : before + moved[c]);
                }
                _balanceCells[a, k * 2].Text = values is { } v1 ? BalanceText(v1.Before, c) : "—";
                _balanceCells[a, k * 2 + 1].Text = values is { } v2 ? BalanceText(v2.After, c) : "—";
            }
        }
    }

    private static string BalanceText(decimal balance, Currency c) =>
        $"{AppCulture.FormatMoney(Math.Abs(balance), c)}  {(balance >= 0 ? Lang.Rep_DebitBalance : Lang.Rep_CreditBalance)}";

    /// <summary>Spreads the voucher amount over the open invoices, oldest first (docs/01 §3).</summary>
    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        if (!AppCulture.TryParseInput(TxtAmount.Text, out var amount)) return;
        var shares = Calc.OldestFirst(_allocs.Select(a => a.Remaining).ToList(), amount);
        for (var i = 0; i < _allocs.Count; i++) _allocs[i].Amount = shares[i] == 0 ? "" : AppCulture.FormatInput(shares[i]);
        IsDirty = true;
        ShowAllocated();
    }

    private void ShowAllocated()
    {
        var sum = _allocs.Sum(a => AppCulture.TryParseInput(a.Amount, out var v) ? v : 0);
        TxtAllocated.Text = string.Format(Lang.Vch_AllocatedFmt, AppCulture.FormatMoney(sum, (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD)));
    }

    private Document? ReadForm()
    {
        AllocGrid.CommitEdit(DataGridEditingUnit.Row, true);
        decimal amount, usdAmount = 0;
        if (IsTransfer)
        {
            // Either amount may stay empty (zero); the service needs at least one above zero.
            static bool Optional(string text, out decimal value)
            {
                value = 0;
                return string.IsNullOrWhiteSpace(text) || AppCulture.TryParseInput(text, out value);
            }
            if (!Optional(TxtAmount.Text, out amount) || !Optional(TxtUsdAmount.Text, out usdAmount))
            {
                SD.Notify(Lang.Err_NumberFormat, NotifyKind.Error);
                return null;
            }
        }
        else if (!AppCulture.TryParseInput(TxtAmount.Text, out amount)) { SD.Notify(Lang.Err_AmountRequired, NotifyKind.Error); return null; }
        var d = new Document
        {
            Id = _doc?.Id ?? 0, Type = _type, Date = DateOnly.FromDateTime(DpDate.SelectedDate ?? DateTime.Today),
            AccountId = CmbAccount.SelectedValue as int?, CashBoxId = CmbCashBox.SelectedValue as int?,
            Currency = IsTransfer ? Currency.IQD : (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD), Amount = amount, Notes = TxtNotes.Text,
            TargetAccountId = IsTransfer ? CmbTarget.SelectedValue as int? : null, UsdAmount = usdAmount,
            SourceDocumentId = CmbSource.SelectedValue as int?,
        };
        foreach (var a in _allocs.Where(a => !string.IsNullOrWhiteSpace(a.Amount)))
        {
            if (!AppCulture.TryParseInput(a.Amount, out var v)) { SD.Notify(Lang.Err_NumberFormat, NotifyKind.Error); return null; }
            if (v > 0) d.Applications.Add(new PaymentApplication { DocumentId = a.DocumentId, Amount = v });
        }
        return d;
    }

    private async Task<int?> SaveDraft(bool notify)
    {
        var d = ReadForm();
        if (d is null) return null;
        var r = await _docs.SaveDraft(d);
        if (!SD.Report(r, notify ? Lang.Doc_DraftSaved : null)) return null;
        _doc = await _docs.Get(r.Value);
        IsDirty = false;
        ApplyState();
        await LoadHelper();
        return r.Value;
    }

    /// <summary>True while a save or a post runs: a second click meanwhile is ignored, so it cannot save a second draft.</summary>
    private bool _busy;

    private async Task Save()
    {
        if (!Editable || _busy) return;
        _busy = true;
        try { await SaveDraft(true); }
        finally { _busy = false; }
    }

    /// <summary>Posts, then comes back to a new empty voucher; the posted one heads the list of previous vouchers (print, PDF).</summary>
    private async Task Post()
    {
        if (!Editable || _busy) return;
        _busy = true;
        try
        {
            var id = await SaveDraft(false);
            if (id is null) return;
            _postKey ??= Guid.NewGuid().ToString("N");
            var r = await _docs.Post(id.Value, _postKey);
            if (!SD.Report(r)) return;
            SD.Notify(string.Format(Lang.Doc_PostedMsg, r.Value!.Number), NotifyKind.Success);
            await LoadHelper();
            await NewVoucher();
        }
        finally { _busy = false; }
    }

    private async void Post_Click(object sender, RoutedEventArgs e) => await Post();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private async void New_Click(object sender, RoutedEventArgs e) => await NewVoucher();

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null || !SD.Confirm(Lang.Ask_DeleteDraft)) return;
        if (SD.Report(await _docs.DeleteDraft(_doc.Id), Lang.Msg_Deleted)) { IsDirty = false; await NewVoucher(); await LoadHelper(); }
    }

    private async void Reverse_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        var reason = DialogWindow.Prompt(Lang.Doc_Reverse, Lang.Ask_ReverseReason);
        if (reason is null) return;
        var r = await _docs.Reverse(_doc.Id, reason, Guid.NewGuid().ToString("N"));
        if (!SD.Report(r)) return;
        SD.Notify(string.Format(Lang.Doc_ReversedMsg, r.Value!.Number), NotifyKind.Success);
        await Load(_doc.Id);
        await LoadHelper();
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is not null) Printing.Open(Printing.DocumentHtml(_doc));
    }

    private async void Pdf_Click(object sender, RoutedEventArgs e)
    {
        if (_doc is null) return;
        BtnPdf.IsEnabled = false;
        try { await Exporter.SavePdf(Printing.DocumentHtml(_doc), $"{EnumText.For(_doc.Type)} #{_doc.Number}"); }
        finally { BtnPdf.IsEnabled = true; }
    }

    private static void Show(UIElement e, bool show) => e.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    private async void Docs_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LstDocs.SelectedItem is not HelperRow row) return;
        if (IsDirty && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        await Load(row.Id);
    }

    /// <summary>Prefills a receipt for an installment sale (from the installments screen).</summary>
    public async Task PrefillReceipt(int accountId, int saleId, decimal amount)
    {
        if (!_ready) { _pendingPrefill = (accountId, saleId, amount); return; }
        _loading = true;
        CmbAccount.SelectedValue = accountId;
        _loading = false;
        await FillOpenInvoices();
        TxtAmount.Text = AppCulture.FormatInput(amount);
        var row = _allocs.FirstOrDefault(a => a.DocumentId == saleId);
        if (row is not null) row.Amount = AppCulture.FormatInput(Math.Min(amount, row.Remaining));
        ShowAllocated();
    }
}
