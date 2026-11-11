using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Stock;

public partial class PageWarehouses : UserControl, IDirtyAware
{
    private readonly WarehouseDataServices _svc = SD.Get<WarehouseDataServices>();
    private int _id;
    private bool _initialized;

    public bool IsDirty => Layout.IsDirty;

    public PageWarehouses()
    {
        InitializeComponent();
        CmbKind.ItemsSource = EnumText.Items<WarehouseKind>();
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
        var rows = await _svc.List(TxtSearch.Text);
        ListGrid.ItemsSource = rows;
        TxtCount.Text = string.Format(Lang.Fmt_Count, rows.Count);
        if (select is not null) ListGrid.SelectedItem = rows.FirstOrDefault(r => r.Id == select);
    }

    private void Clear()
    {
        _id = 0;
        Layout.FormTitle = Lang.Form_New;
        TxtName.Text = "";
        CmbKind.SelectedValue = WarehouseKind.Sellable;
        CmbKind.IsEnabled = true;
        ChkDefault.IsChecked = false;
        ChkActive.IsChecked = true;
        TxtSystemNote.Visibility = Visibility.Collapsed;
        ListGrid.SelectedItem = null;
        Layout.MarkClean();
        TxtName.Focus();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGrid.SelectedItem is not Warehouse w) return;
        _id = w.Id;
        Layout.FormTitle = w.Name;
        TxtName.Text = w.Name;
        CmbKind.SelectedValue = w.Kind;
        CmbKind.IsEnabled = w.SystemCode is null;
        ChkDefault.IsChecked = w.IsDefault;
        ChkActive.IsChecked = w.IsActive;
        TxtSystemNote.Visibility = w.SystemCode is null ? Visibility.Collapsed : Visibility.Visible;
        Layout.MarkClean();
    }

    private async Task Save()
    {
        var r = await _svc.Save(new Warehouse
        {
            Id = _id, Name = TxtName.Text, Kind = (WarehouseKind)(CmbKind.SelectedValue ?? WarehouseKind.Sellable),
            IsDefault = ChkDefault.IsChecked == true, IsActive = ChkActive.IsChecked == true,
        });
        if (!SD.Report(r, Lang.Msg_Saved)) return;
        await Reload(r.Value);
        Layout.MarkClean();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_id == 0 || !SD.Confirm(Lang.Ask_Delete)) return;
        if (SD.Report(await _svc.Delete(_id), Lang.Msg_Deleted)) { Clear(); await Reload(); }
    }

    private void New_Click(object sender, RoutedEventArgs e) => Clear();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private async void Search_Changed(object sender, TextChangedEventArgs e) => await Reload();
}
