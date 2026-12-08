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

/// <summary>Receipt, payment, expense, account opening and installment discount vouchers.</summary>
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

    public PageVoucher(DocumentType type)
    {
        InitializeComponent();
        _type = type;
        TxtTitle.Text = EnumText.For(type);
        TxtSubtitle.Text = Lang.ResourceManager.GetString("DocSub_" + type, Lang.Culture) ?? "";
        LblAccount.Text = type switch
        {
            DocumentType.Receipt => Lang.Vch_From,
            DocumentType.Payment => Lang.Vch_To,
            DocumentType.Expense => Lang.Vch_ExpenseAccount,
            _ => Lang.Lbl_Account,
        };
        LblAmount.Text = type == DocumentType.AccountOpening ? Lang.Vch_OpeningAmount : Lang.Lbl_Amount;
        FCashBox.Visibility = type is DocumentType.AccountOpening or DocumentType.InstallmentDiscount ? Visibility.Collapsed : Visibility.Visible;
        FSource.Visibility = type == DocumentType.InstallmentDiscount ? Visibility.Visible : Visibility.Collapsed;
        ArrangeVoucherHeaderFields();
        if (Allocates)
        {
            AllocationPanel.Visibility = Visibility.Visible;
        }
        else
        {
            AllocationPanel.Visibility = Visibility.Collapsed;
            Grid.SetColumn(PreviousDocumentsPanel, 0);
            Grid.SetColumnSpan(PreviousDocumentsPanel, 3);
        }
        BtnReverse.Visibility = SD.User.Has(Permissions.PostingCancel) ? Visibility.Visible : Visibility.Collapsed;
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
            AccountKind[] kinds = _type switch
            {
                DocumentType.Expense => [AccountKind.Expense],
                DocumentType.InstallmentDiscount => [AccountKind.Customer],
                DocumentType.AccountOpening => [AccountKind.Customer, AccountKind.Supplier, AccountKind.CashBox, AccountKind.Expense],
                _ => [AccountKind.Customer, AccountKind.Supplier, AccountKind.Expense],
            };
            CmbAccount.ItemsSource = all.Where(a => kinds.Contains(a.Kind)).ToList();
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
        CmbAccount.SelectedIndex = -1;
        CmbCashBox.SelectedIndex = (CmbCashBox.ItemsSource as List<Account>)?.Count == 1 ? 0 : -1;
        TxtAmount.Text = TxtNotes.Text = "";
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
        CmbCashBox.SelectedValue = d.CashBoxId;
        CmbCurrency.SelectedValue = d.Currency;
        DpDate.SelectedDate = d.Date.ToDateTime(TimeOnly.MinValue);
        TxtAmount.Text = AppCulture.FormatInput(d.Amount);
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
    }

    private void ApplyState()
    {
        var editable = Editable;
        foreach (var c in new Control[] { CmbAccount, CmbCashBox, CmbCurrency, CmbSource, DpDate, TxtAmount, TxtNotes }) c.IsEnabled = editable;
        AllocGrid.IsReadOnly = !editable;
        BtnPost.IsEnabled = BtnSave.IsEnabled = editable;
        BtnDelete.Visibility = editable && _doc is not null ? Visibility.Visible : Visibility.Collapsed;
        BtnReverse.IsEnabled = _doc?.Status == DocumentStatus.Posted && _doc.ReversalOfId is null;
        BtnPrint.IsEnabled = _doc?.Status is DocumentStatus.Posted or DocumentStatus.Reversed;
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
        TxtBalance.Text = "—";
        if (CmbAccount.SelectedValue is not int acc || !SD.User.Has(Permissions.ReportsView)) return;
        var currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var rows = await SD.Get<ReportService>().Statement(acc, currency, today, today);
        TxtBalance.Text = AppCulture.FormatMoney(rows.Last().Balance, currency);
    }

    private void Amount_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_loading) IsDirty = true;
    }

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
        if (!AppCulture.TryParseInput(TxtAmount.Text, out var amount)) { SD.Notify(Lang.Err_AmountRequired, NotifyKind.Error); return null; }
        var d = new Document
        {
            Id = _doc?.Id ?? 0, Type = _type, Date = DateOnly.FromDateTime(DpDate.SelectedDate ?? DateTime.Today),
            AccountId = CmbAccount.SelectedValue as int?, CashBoxId = CmbCashBox.SelectedValue as int?,
            Currency = (Currency)(CmbCurrency.SelectedValue ?? Currency.IQD), Amount = amount, Notes = TxtNotes.Text,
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

    private async Task Save()
    {
        if (Editable) await SaveDraft(true);
    }

    private async Task Post()
    {
        if (!Editable) return;
        var id = await SaveDraft(false);
        if (id is null) return;
        _postKey ??= Guid.NewGuid().ToString("N");
        var r = await _docs.Post(id.Value, _postKey);
        if (!SD.Report(r)) return;
        SD.Notify(string.Format(Lang.Doc_PostedMsg, r.Value!.Number), NotifyKind.Success);
        await Load(id.Value);
        await LoadHelper();
        await ShowBalance();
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
