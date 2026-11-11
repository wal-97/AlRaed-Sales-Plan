using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Stock;

public partial class PageGroups : UserControl, IDirtyAware
{
    private readonly GroupDataServices _svc = SD.Get<GroupDataServices>();
    private int _id;
    private bool _initialized;

    public bool IsDirty => Layout.IsDirty;

    public PageGroups()
    {
        InitializeComponent();
        PageKeys.Attach(this, Clear, Save);
        Loaded += async (_, _) =>
        {
            if (_initialized) return; // tab switches reload the control; keep the form as the user left it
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
        TxtColor.Text = new ProductGroup().Color; // the entity's default, not a colour written in the view
        TxtSort.Text = "0";
        ChkActive.IsChecked = true;
        ListGrid.SelectedItem = null;
        Layout.MarkClean();
        TxtName.Focus();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGrid.SelectedItem is not ProductGroup g) return;
        _id = g.Id;
        Layout.FormTitle = g.Name;
        TxtName.Text = g.Name;
        TxtColor.Text = g.Color;
        TxtSort.Text = g.SortOrder.ToString();
        ChkActive.IsChecked = g.IsActive;
        Layout.MarkClean();
    }

    private async Task Save()
    {
        int.TryParse(TxtSort.Text, out var sort);
        var r = await _svc.Save(new ProductGroup
        {
            Id = _id, Name = TxtName.Text, Color = TxtColor.Text, SortOrder = sort, IsActive = ChkActive.IsChecked == true,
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
