using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Admin;

public partial class PageUsers : UserControl, IDirtyAware
{
    private readonly UserDataServices _svc = SD.Get<UserDataServices>();
    private readonly RoleDataServices _roles = SD.Get<RoleDataServices>();
    private int _id;
    private bool _initialized;

    public bool IsDirty => Layout.IsDirty;

    public PageUsers()
    {
        InitializeComponent();
        PageKeys.Attach(this, Clear, Save);
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            CmbRole.ItemsSource = await _roles.List();
            await LoadCashBoxes();
            Clear();
            await Reload();
        };
    }

    /// <summary>All cash boxes, inactive ones marked, so a user still bound to one keeps the binding when saved.</summary>
    private async Task LoadCashBoxes()
    {
        var boxes = new List<Choice<int?>> { new(null, Lang.None) };
        boxes.AddRange((await SD.Get<EntityDB.ServicesFolder.MasterFolder.AccountDataServices>().List(Utility.AccountKind.CashBox))
            .Select(a => new Choice<int?>(a.Id, a.IsActive ? a.Name : $"{a.Name} ({Lang.Lbl_InactiveTag})")));
        var keep = CmbCashBox.SelectedValue;
        var wasDirty = Layout.IsDirty;
        CmbCashBox.ItemsSource = boxes;
        if (keep is null) CmbCashBox.SelectedIndex = 0; else CmbCashBox.SelectedValue = keep;
        if (!wasDirty) Layout.MarkClean(); // refreshing the list is not an edit
    }

    private async Task Reload(int? select = null)
    {
        await LoadCashBoxes();
        var rows = await _svc.List();
        ListGrid.ItemsSource = rows;
        TxtCount.Text = string.Format(Lang.Fmt_Count, rows.Count);
        if (select is not null) ListGrid.SelectedItem = rows.FirstOrDefault(r => r.Id == select);
    }

    private void Clear()
    {
        _id = 0;
        Layout.FormTitle = Lang.Form_New;
        TxtName.Text = TxtLogName.Text = "";
        TxtPassword.Clear();
        CmbRole.SelectedIndex = -1;
        CmbCashBox.SelectedIndex = 0;
        ChkActive.IsChecked = true;
        TxtPasswordHint.Visibility = Visibility.Collapsed;
        ListGrid.SelectedItem = null;
        Layout.MarkClean();
        TxtName.Focus();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGrid.SelectedItem is not UserRow u) return;
        _id = u.Id;
        Layout.FormTitle = u.Name;
        TxtName.Text = u.Name;
        TxtLogName.Text = u.LogName;
        CmbRole.SelectedValue = u.RoleId;
        if (u.CashBoxId is null) CmbCashBox.SelectedIndex = 0; else CmbCashBox.SelectedValue = u.CashBoxId;
        ChkActive.IsChecked = u.IsActive;
        TxtPassword.Clear();
        TxtPasswordHint.Visibility = Visibility.Visible;
        Layout.MarkClean();
    }

    private async Task Save()
    {
        var r = await _svc.Save(new UserEdit(_id, TxtName.Text, TxtLogName.Text, (int?)CmbRole.SelectedValue ?? 0,
            ChkActive.IsChecked == true, string.IsNullOrEmpty(TxtPassword.Password) ? null : TxtPassword.Password, CmbCashBox.SelectedValue as int?));
        if (!SD.Report(r, Lang.Msg_Saved)) return;
        TxtPassword.Clear();
        await Reload(r.Value);
        Layout.MarkClean();
    }

    private void New_Click(object sender, RoutedEventArgs e) => Clear();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
}
