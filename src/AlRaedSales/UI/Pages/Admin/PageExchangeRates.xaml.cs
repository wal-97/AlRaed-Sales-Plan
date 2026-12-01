using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Admin;

/// <summary>Daily USD to IQD rate entered by the manager; documents store the rate at posting time.</summary>
public partial class PageExchangeRates : UserControl, IDirtyAware
{
    private readonly ExchangeRateDataServices _svc = SD.Get<ExchangeRateDataServices>();
    private int _id;
    private bool _initialized;

    public bool IsDirty => Layout.IsDirty;

    public PageExchangeRates()
    {
        InitializeComponent();
        PageKeys.Attach(this, Clear, Save);
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            Clear();
            await Reload();
        };
    }

    private async Task Reload(int? select = null)
    {
        var rows = await _svc.List();
        ListGrid.ItemsSource = rows;
        TxtCount.Text = string.Format(Lang.Fmt_Count, rows.Count);
        if (select is not null) ListGrid.SelectedItem = rows.FirstOrDefault(r => r.Id == select);
    }

    private void Clear()
    {
        _id = 0;
        Layout.FormTitle = Lang.Form_New;
        DpDate.SelectedDate = DateTime.Today;
        TxtRate.Text = "";
        ListGrid.SelectedItem = null;
        Layout.MarkClean();
        TxtRate.Focus();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGrid.SelectedItem is not ExchangeRate x) return;
        _id = x.Id;
        Layout.FormTitle = x.Date.ToString("yyyy/MM/dd");
        DpDate.SelectedDate = x.Date.ToDateTime(TimeOnly.MinValue);
        TxtRate.Text = Numbers.Edit(x.UsdToIqd);
        Layout.MarkClean();
    }

    private async Task Save()
    {
        if (!Numbers.TryParse(TxtRate.Text, out var rate) || DpDate.SelectedDate is null)
        {
            SD.Notify(Lang.Err_RatePositive, NotifyKind.Error);
            return;
        }
        var r = await _svc.Save(new ExchangeRate { Id = _id, Date = DateOnly.FromDateTime(DpDate.SelectedDate.Value), UsdToIqd = rate });
        if (!SD.Report(r, Lang.Msg_Saved)) return;
        SD.Main?.RefreshRate(); // the top bar's rate chip
        await Reload(r.Value);
        Layout.MarkClean();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_id == 0 || !SD.Confirm(Lang.Ask_Delete)) return;
        if (SD.Report(await _svc.Delete(_id), Lang.Msg_Deleted)) { SD.Main?.RefreshRate(); Clear(); await Reload(); }
    }

    private void New_Click(object sender, RoutedEventArgs e) => Clear();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
}
