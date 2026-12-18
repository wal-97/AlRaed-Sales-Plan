using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.Utils;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Installments;

public sealed record PreviewRow(string Customer, long? SaleNumber, int Seq, DateOnly DueDate, decimal Amount, decimal Paid, decimal Discounted,
    decimal Remaining, int DaysLate);

/// <summary>Installment plans and dues (analysis p.7, docs/01 §3).</summary>
public partial class PageInstallments : UserControl
{
    private readonly InstallmentService _svc = SD.Get<InstallmentService>();
    private readonly DocumentService _docs = SD.Get<DocumentService>();
    private bool _initialized;
    private bool _hasPlan;
    private bool _selectingSale;
    private bool _resettingForm;
    private int? _pendingSaleId;
    private int? _formSaleId;

    /// <param name="dueMode">Opens on the due list (the "due installments" menu) instead of a new plan.</param>
    public PageInstallments(bool dueMode = false)
    {
        InitializeComponent();
        if (dueMode) ModeDue.IsChecked = true;
        ExportBar.Source = () => Exporter.FromGrid(DuesGrid, TxtGridTitle.Text, "", [(Lang.Export_Totals, TxtSummary.Text)]);
        DpFirst.SelectedDate = DateTime.Today.AddMonths(1);
        DpUntil.SelectedDate = DateTime.Today;
        BtnDiscount.Visibility = SD.User.Has(Permissions.InstallmentsDiscount) ? Visibility.Visible : Visibility.Collapsed;
        Loaded += async (_, _) =>
        {
            if (!_initialized)
            {
                CmbCustomer.ItemsSource = await SD.Get<AccountDataServices>().List(AccountKind.Customer, includeInactive: false);
                var cashBoxes = await SD.Get<AccountDataServices>().List(AccountKind.CashBox, includeInactive: false);
                var availableCashBoxes = cashBoxes.Where(a => SD.User.CashBoxId is null || a.Id == SD.User.CashBoxId).ToList();
                CmbCashBox.ItemsSource = availableCashBoxes;
                if (SD.User.CashBoxId is not null) CmbCashBox.SelectedValue = SD.User.CashBoxId;
                else if (availableCashBoxes.Count == 1) CmbCashBox.SelectedValue = availableCashBoxes[0].Id;
                TxtDownPayment.IsEnabled = SD.User.Has(Permissions.ReceiptPost);
                _initialized = true;
                SetCashBoxVisibility();
            }

            var pending = _pendingSaleId;
            _pendingSaleId = null;
            if (pending is not null) await SelectSale(pending.Value);
            else await Refresh();
        };
    }

    public async Task OpenSale(int saleId)
    {
        if (!_initialized)
        {
            _pendingSaleId = saleId;
            return;
        }
        await SelectSale(saleId);
    }

    private async Task SelectSale(int saleId)
    {
        var sale = await _docs.Get(saleId);
        if (sale is null || sale.Type != DocumentType.Sale || sale.Status != DocumentStatus.Posted) return;

        _selectingSale = true;
        try
        {
            ModePlan.IsChecked = true;
            CmbCustomer.SelectedValue = sale.AccountId;
            await FillSales();
            CmbSale.SelectedValue = sale.Id;
        }
        finally
        {
            _selectingSale = false;
        }
        await Refresh();
    }

    private async Task FillSales()
    {
        var selectedSaleId = CmbSale.SelectedValue as int?;
        var wasSelectingSale = _selectingSale;
        _selectingSale = true;
        try
        {
            CmbSale.ItemsSource = null;
            if (CmbCustomer.SelectedValue is not int acc) return;
            var rows = await _docs.List(DocumentType.Sale, accountId: acc, take: 500, includeDrafts: false);
            var choices = rows.Where(r => r.Status == DocumentStatus.Posted && r.Remaining > 0)
                .Select(r => new Choice<int?>(r.Id,
                    $"#{r.Number}  {r.Date:yyyy/MM/dd}  {Lang.Doc_Remaining} {r.Remaining:#,0} {EnumText.For(r.Currency)}")).ToList();
            CmbSale.ItemsSource = choices;
            if (selectedSaleId is not null && choices.Any(x => x.Value == selectedSaleId)) CmbSale.SelectedValue = selectedSaleId;
        }
        finally
        {
            _selectingSale = wasSelectingSale;
        }
    }

    private async Task Refresh()
    {
        var dueMode = ModeDue.IsChecked == true;
        FSale.Visibility = dueMode ? Visibility.Collapsed : Visibility.Visible;
        FUntil.Visibility = dueMode ? Visibility.Visible : Visibility.Collapsed;
        PlanCard.Visibility = dueMode ? Visibility.Collapsed : Visibility.Visible;
        FormColumn.Width = new GridLength(dueMode ? 0 : 420);
        TxtPlanDetails.Visibility = Visibility.Collapsed;
        TxtPlanDetails.Text = "";

        if (dueMode)
        {
            var until = DateOnly.FromDateTime(DpUntil.SelectedDate ?? DateTime.Today);
            var rows = await _svc.Dues(CmbCustomer.SelectedValue as int?, onlyOpen: true, dueUntil: until);
            DuesGrid.ItemsSource = rows;
            TxtGridTitle.Text = Lang.Nav_PlanDue;
            TxtSummary.Text = string.Format(Lang.Inst_SummaryFmt, rows.Count, rows.Sum(r => r.Remaining).ToString("#,0", AppCulture.Culture));
            return;
        }

        var selectedSaleId = CmbSale.SelectedValue is int selected ? selected : (int?)null;
        if (_formSaleId != selectedSaleId)
        {
            _formSaleId = selectedSaleId;
            _resettingForm = true;
            TxtDownPayment.Text = "0";
            TxtGuarantorName.Text = TxtGuarantorPhone.Text = TxtGuarantorAddress.Text = "";
            _resettingForm = false;
            SetCashBoxVisibility();
        }

        _hasPlan = false;
        DuesGrid.ItemsSource = null;
        TxtGridTitle.Text = Lang.Inst_Schedule;
        TxtSummary.Text = TxtRemaining.Text = TxtSaleInfo.Text = "";
        if (CmbSale.SelectedValue is not int saleId) { ApplyButtons(); return; }

        var dues = await _svc.Dues(saleId: saleId);
        if (dues.Count > 0)
        {
            _hasPlan = true;
            DuesGrid.ItemsSource = dues;
            TxtSummary.Text = string.Format(Lang.Inst_SummaryFmt, dues.Count, dues.Sum(r => r.Remaining).ToString("#,0", AppCulture.Culture));
            var plan = dues[0];
            TxtPlanDetails.Text = string.Format(Lang.Inst_PlanDetailsFmt, plan.GuarantorName ?? "—", plan.GuarantorPhone ?? "—",
                plan.GuarantorAddress ?? "—", plan.DownPayment.ToString("#,0.##", AppCulture.Culture), EnumText.For(plan.Currency));
            TxtPlanDetails.Visibility = Visibility.Visible;
        }
        else await Preview();
        var sale = (await _docs.List(DocumentType.Sale, accountId: CmbCustomer.SelectedValue as int?, take: 500))
            .FirstOrDefault(r => r.Id == saleId);
        var remaining = sale?.Remaining ?? 0;
        TxtSaleInfo.Text = sale is null ? "" : string.Format(Lang.Inst_SaleInfoFmt, sale.Number?.ToString() ?? "—",
            remaining.ToString("#,0", AppCulture.Culture), EnumText.For(sale.Currency));
        var downPayment = AppCulture.TryParseInput(TxtDownPayment.Text, out var amount) && amount > 0 ? amount : 0;
        TxtRemaining.Text = sale is null ? "" : string.Format(Lang.Inst_FinancedFmt,
            Math.Max(remaining - downPayment, 0).ToString("#,0", AppCulture.Culture), EnumText.For(sale.Currency));
        ApplyButtons();
    }

    private void ApplyButtons()
    {
        var sale = CmbSale.SelectedValue is int;
        BtnCreate.IsEnabled = sale && !_hasPlan;
        BtnCancelPlan.IsEnabled = _hasPlan;
        BtnPay.IsEnabled = BtnDiscount.IsEnabled = _hasPlan;
        TxtCount.IsEnabled = DpFirst.IsEnabled = sale && !_hasPlan;
        TxtDownPayment.IsEnabled = sale && !_hasPlan && SD.User.Has(Permissions.ReceiptPost);
        CmbCashBox.IsEnabled = TxtDownPayment.IsEnabled;
        TxtGuarantorName.IsEnabled = TxtGuarantorPhone.IsEnabled = TxtGuarantorAddress.IsEnabled = sale && !_hasPlan;
    }

    /// <summary>Schedule preview before creating the plan.</summary>
    private async Task Preview()
    {
        if (CmbSale.SelectedValue is not int saleId || !int.TryParse(TxtCount.Text, out var count) || DpFirst.SelectedDate is null) return;
        if (!AppCulture.TryParseInput(TxtDownPayment.Text, out var downPayment))
        {
            DuesGrid.ItemsSource = null;
            return;
        }
        var r = await _svc.Preview(saleId, count, DateOnly.FromDateTime(DpFirst.SelectedDate.Value), downPayment);
        if (!r.IsOk) { DuesGrid.ItemsSource = null; return; }
        var customer = (CmbCustomer.SelectedItem as Account)?.Name ?? "";
        var sale = await _docs.Get(saleId);
        DuesGrid.ItemsSource = r.Value!.Select(x => new PreviewRow(customer, sale?.Number, x.Seq, x.Due, x.Amount, 0, 0, x.Amount, 0)).ToList();
        TxtGridTitle.Text = Lang.Inst_PreviewTitle;
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSale.SelectedValue is not int saleId || !int.TryParse(TxtCount.Text, out var count) || DpFirst.SelectedDate is null) return;
        if (!AppCulture.TryParseInput(TxtDownPayment.Text, out var downPayment)) return;
        BtnCreate.IsEnabled = false;
        try
        {
            if (downPayment > 0)
            {
                var sale = await _docs.Get(saleId);
                if (!DialogWindow.Confirm(string.Format(Lang.Inst_ConfirmDownPaymentFmt,
                        downPayment.ToString("#,0.##", AppCulture.Culture), sale?.Number?.ToString() ?? "—",
                        sale is null ? "" : EnumText.For(sale.Currency)))) return;
            }
            var r = await _svc.CreatePlan(saleId, count, DateOnly.FromDateTime(DpFirst.SelectedDate.Value), TxtGuarantorName.Text,
                TxtGuarantorPhone.Text, TxtGuarantorAddress.Text, downPayment, CmbCashBox.SelectedValue as int?);
            var success = downPayment > 0 ? Lang.Inst_CreatedWithDownPayment : Lang.Inst_Created;
            if (SD.Report(r, success))
            {
                if (downPayment > 0) await FillSales();
                await Refresh();
            }
        }
        finally
        {
            ApplyButtons();
        }
    }

    private async void CancelPlan_Click(object sender, RoutedEventArgs e)
    {
        if (DuesGrid.ItemsSource is not IEnumerable<DueRow> dues || !dues.Any() || !SD.Confirm(Lang.Ask_CancelPlan)) return;
        if (SD.Report(await _svc.CancelPlan(dues.First().PlanId), Lang.Inst_Cancelled)) await Refresh();
    }

    /// <summary>Payment goes through a receipt allocated to the sale; the posting spreads it oldest first.</summary>
    private async void Pay_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSale.SelectedValue is not int saleId || CmbCustomer.SelectedValue is not int acc) return;
        var next = (DuesGrid.ItemsSource as IEnumerable<DueRow>)?.FirstOrDefault(d => d.Remaining > 0)?.Remaining ?? 0;
        var item = SM.Find("receipt");
        if (item is null || SD.Main is null) return;
        SD.Main.OpenPage(item);
        if (SD.Main.CurrentPage is PageVoucher v) await v.PrefillReceipt(acc, saleId, next);
    }

    private async void Discount_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSale.SelectedValue is not int saleId || CmbCustomer.SelectedValue is not int acc) return;
        var text = DialogWindow.Prompt(Lang.Inst_Discount, Lang.Ask_DiscountAmount);
        if (text is null || !AppCulture.TryParseInput(text, out var amount) || amount <= 0) return;
        var draft = await _docs.SaveDraft(new Document { Type = DocumentType.InstallmentDiscount, AccountId = acc, SourceDocumentId = saleId, Amount = amount });
        if (!SD.Report(draft)) return;
        var posted = await _docs.Post(draft.Value, Guid.NewGuid().ToString("N"));
        if (SD.Report(posted, Lang.Inst_DiscountDone)) await Refresh();
    }

    private async void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_initialized && !_selectingSale) await Refresh();
    }

    private async void Customer_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_selectingSale) return;
        await FillSales();
        await Refresh();
    }

    private async void Sale_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_selectingSale) await Refresh();
    }
    private async void Preview_Changed(object? sender, EventArgs e)
    {
        if (_initialized && !_hasPlan) await Preview();
    }

    private async void DownPayment_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_initialized || _resettingForm) return;
        SetCashBoxVisibility();
        if (!_hasPlan) await Refresh();
    }

    private void SetCashBoxVisibility()
    {
        var hasPayment = AppCulture.TryParseInput(TxtDownPayment.Text, out var amount) && amount > 0;
        FCashBox.Visibility = hasPayment ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Until_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_initialized) await Refresh();
    }
}
