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
    /// <summary>A sale to open with (set by the sale screen's "installments" button).</summary>
    public static int? PendingSaleId { get; set; }

    private readonly InstallmentService _svc = SD.Get<InstallmentService>();
    private readonly DocumentService _docs = SD.Get<DocumentService>();
    private bool _initialized;
    private bool _hasPlan;

    public PageInstallments()
    {
        InitializeComponent();
        DpFirst.SelectedDate = DateTime.Today.AddMonths(1);
        DpUntil.SelectedDate = DateTime.Today;
        BtnDiscount.Visibility = SD.User.Has(Permissions.InstallmentsDiscount) ? Visibility.Visible : Visibility.Collapsed;
        Loaded += async (_, _) =>
        {
            var pending = PendingSaleId;
            PendingSaleId = null;
            if (!_initialized)
            {
                _initialized = true;
                CmbCustomer.ItemsSource = await SD.Get<AccountDataServices>().List(AccountKind.Customer, includeInactive: false);
            }
            if (pending is not null && await _docs.Get(pending.Value) is { } sale)
            {
                ModePlan.IsChecked = true;
                CmbCustomer.SelectedValue = sale.AccountId;
                await FillSales();
                CmbSale.SelectedValue = sale.Id;
            }
            await Refresh();
        };
    }

    private async Task FillSales()
    {
        CmbSale.ItemsSource = null;
        if (CmbCustomer.SelectedValue is not int acc) return;
        var rows = await _docs.List(DocumentType.Sale, accountId: acc, take: 500, includeDrafts: false);
        CmbSale.ItemsSource = rows.Where(r => r.Status == DocumentStatus.Posted && r.Remaining > 0)
            .Select(r => new Choice<int?>(r.Id, $"#{r.Number}  {r.Date:yyyy/MM/dd}  {Lang.Doc_Remaining} {r.Remaining:#,0}")).ToList();
    }

    private async Task Refresh()
    {
        var dueMode = ModeDue.IsChecked == true;
        FSale.Visibility = dueMode ? Visibility.Collapsed : Visibility.Visible;
        FUntil.Visibility = dueMode ? Visibility.Visible : Visibility.Collapsed;
        PlanCard.Visibility = dueMode ? Visibility.Collapsed : Visibility.Visible;
        FormColumn.Width = new GridLength(dueMode ? 0 : 360);

        if (dueMode)
        {
            var until = DateOnly.FromDateTime(DpUntil.SelectedDate ?? DateTime.Today);
            var rows = await _svc.Dues(CmbCustomer.SelectedValue as int?, onlyOpen: true, dueUntil: until);
            DuesGrid.ItemsSource = rows;
            TxtGridTitle.Text = Lang.Nav_PlanDue;
            TxtSummary.Text = string.Format(Lang.Inst_SummaryFmt, rows.Count, rows.Sum(r => r.Remaining).ToString("#,0", AppCulture.Culture));
            return;
        }

        _hasPlan = false;
        DuesGrid.ItemsSource = null;
        TxtGridTitle.Text = Lang.Inst_Schedule;
        TxtSummary.Text = TxtRemaining.Text = "";
        if (CmbSale.SelectedValue is not int saleId) { ApplyButtons(); return; }

        var dues = await _svc.Dues(saleId: saleId);
        if (dues.Count > 0)
        {
            _hasPlan = true;
            DuesGrid.ItemsSource = dues;
            TxtSummary.Text = string.Format(Lang.Inst_SummaryFmt, dues.Count, dues.Sum(r => r.Remaining).ToString("#,0", AppCulture.Culture));
        }
        else await Preview();
        var remaining = (await _docs.List(DocumentType.Sale, accountId: CmbCustomer.SelectedValue as int?, take: 500)).FirstOrDefault(r => r.Id == saleId)?.Remaining ?? 0;
        TxtRemaining.Text = string.Format(Lang.Inst_RemainingFmt, remaining.ToString("#,0", AppCulture.Culture));
        ApplyButtons();
    }

    private void ApplyButtons()
    {
        var sale = CmbSale.SelectedValue is int;
        BtnCreate.IsEnabled = sale && !_hasPlan;
        BtnCancelPlan.IsEnabled = _hasPlan;
        BtnPay.IsEnabled = BtnDiscount.IsEnabled = _hasPlan;
    }

    /// <summary>Schedule preview before creating the plan.</summary>
    private async Task Preview()
    {
        if (CmbSale.SelectedValue is not int saleId || !int.TryParse(TxtCount.Text, out var count) || DpFirst.SelectedDate is null) return;
        var r = await _svc.Preview(saleId, count, DateOnly.FromDateTime(DpFirst.SelectedDate.Value));
        if (!r.IsOk) { DuesGrid.ItemsSource = null; return; }
        var customer = (CmbCustomer.SelectedItem as Account)?.Name ?? "";
        DuesGrid.ItemsSource = r.Value!.Select(x => new PreviewRow(customer, null, x.Seq, x.Due, x.Amount, 0, 0, x.Amount, 0)).ToList();
        TxtGridTitle.Text = Lang.Inst_PreviewTitle;
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSale.SelectedValue is not int saleId || !int.TryParse(TxtCount.Text, out var count) || DpFirst.SelectedDate is null) return;
        var r = await _svc.CreatePlan(saleId, count, DateOnly.FromDateTime(DpFirst.SelectedDate.Value), TxtGuarantor.Text);
        if (SD.Report(r, Lang.Inst_Created)) await Refresh();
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
        if (_initialized) await Refresh();
    }

    private async void Customer_Changed(object sender, SelectionChangedEventArgs e)
    {
        await FillSales();
        await Refresh();
    }

    private async void Sale_Changed(object sender, SelectionChangedEventArgs e) => await Refresh();
    private async void Preview_Changed(object? sender, EventArgs e)
    {
        if (_initialized && !_hasPlan) await Preview();
    }
    private async void Until_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_initialized) await Refresh();
    }
}
