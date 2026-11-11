using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Accounts;

/// <summary>Accounts of one kind (customers, suppliers, cash boxes, expenses, or the system accounts).</summary>
public partial class PageAccounts : UserControl, IDirtyAware
{
    private readonly AccountDataServices _svc = SD.Get<AccountDataServices>();
    private readonly AccountKind _kind;
    private Account? _current;
    private bool _initialized;

    public bool IsDirty => Layout.IsDirty;

    public PageAccounts(AccountKind kind)
    {
        InitializeComponent();
        _kind = kind;
        Layout.Title = kind switch
        {
            AccountKind.Customer => Lang.Nav_Customers,
            AccountKind.Supplier => Lang.Nav_Suppliers,
            AccountKind.CashBox => Lang.Nav_CashBoxes,
            AccountKind.Expense => Lang.Nav_Expenses,
            _ => Lang.Nav_SystemAccounts,
        };
        Layout.Subtitle = kind == AccountKind.System ? Lang.Sub_SystemAccounts : Lang.Sub_Accounts;
        // "None" keeps a customer without a default price level as it is when saved unchanged.
        var levels = new List<Choice<PriceLevel?>> { new(null, Lang.None) };
        levels.AddRange(EnumText.Items<PriceLevel>().Select(c => new Choice<PriceLevel?>(c.Value, c.Text)));
        CmbPriceLevel.ItemsSource = levels;
        PanelCustomer.Visibility = kind == AccountKind.Customer ? Visibility.Visible : Visibility.Collapsed;
        BtnNew.IsEnabled = kind != AccountKind.System; // system accounts are seeded, never created
        PageKeys.Attach(this, () => { if (BtnNew.IsEnabled) Clear(); }, Save);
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
        if (!_initialized) return;
        var rows = await _svc.List(_kind, TxtSearch.Text, ChkShowInactive.IsChecked == true);
        ListGrid.ItemsSource = rows;
        TxtCount.Text = string.Format(Lang.Fmt_Count, rows.Count);
        if (select is not null) ListGrid.SelectedItem = rows.FirstOrDefault(r => r.Id == select);
    }

    private void Clear()
    {
        _current = null;
        Layout.FormTitle = Lang.Form_New;
        TxtName.Text = TxtPhone.Text = TxtAddress.Text = TxtNotes.Text = "";
        CmbPriceLevel.SelectedIndex = 0;
        ChkActive.IsChecked = true;
        ChkActive.IsEnabled = true;
        BtnDelete.IsEnabled = _kind != AccountKind.System;
        TxtSystemNote.Visibility = Visibility.Collapsed;
        ListGrid.SelectedItem = null;
        Layout.MarkClean();
        TxtName.Focus();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGrid.SelectedItem is not Account a) return;
        _current = a;
        Layout.FormTitle = a.Name;
        TxtName.Text = a.Name;
        TxtPhone.Text = a.Phone ?? "";
        TxtAddress.Text = a.Address ?? "";
        TxtNotes.Text = a.Notes ?? "";
        if (a.DefaultPriceLevel is null) CmbPriceLevel.SelectedIndex = 0; else CmbPriceLevel.SelectedValue = a.DefaultPriceLevel;
        ChkActive.IsChecked = a.IsActive;
        ChkActive.IsEnabled = !a.IsSystem;
        BtnDelete.IsEnabled = !a.IsSystem;
        TxtSystemNote.Visibility = a.IsSystem ? Visibility.Visible : Visibility.Collapsed;
        Layout.MarkClean();
    }

    private async Task Save()
    {
        if (_current is null && _kind == AccountKind.System) return;
        var r = await _svc.Save(new Account
        {
            Id = _current?.Id ?? 0, Name = TxtName.Text, Kind = _current?.Kind ?? _kind, Phone = TxtPhone.Text,
            Address = TxtAddress.Text, Notes = TxtNotes.Text,
            DefaultPriceLevel = _kind == AccountKind.Customer || _current?.Kind == AccountKind.Customer ? (PriceLevel?)CmbPriceLevel.SelectedValue : null,
            IsActive = ChkActive.IsChecked == true,
        });
        if (!SD.Report(r, Lang.Msg_Saved)) return;
        await Reload(r.Value);
        Layout.MarkClean();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null || !SD.Confirm(Lang.Ask_Delete)) return;
        if (SD.Report(await _svc.Delete(_current.Id), Lang.Msg_Deleted)) { Clear(); await Reload(); }
    }

    private void New_Click(object sender, RoutedEventArgs e) => Clear();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
    private async void Filter_Changed(object sender, RoutedEventArgs e) => await Reload();
}
