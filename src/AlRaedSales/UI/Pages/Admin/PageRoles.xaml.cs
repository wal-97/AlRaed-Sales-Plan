using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Domain.Security;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Admin;

/// <summary>Roles and their permission sets. The administrator role always has every permission.</summary>
public partial class PageRoles : UserControl, IDirtyAware
{
    private readonly RoleDataServices _svc = SD.Get<RoleDataServices>();
    private readonly Dictionary<string, CheckBox> _boxes = [];
    private RoleRow? _current;
    private bool _initialized;

    public bool IsDirty => Layout.IsDirty;

    public PageRoles()
    {
        InitializeComponent();
        foreach (var key in Permissions.All)
        {
            var box = new CheckBox { Content = PermissionText(key), Tag = key, Margin = new Thickness(0, 10, 0, 0) };
            _boxes[key] = box;
            PermPanel.Children.Add(box);
        }
        PageKeys.Attach(this, Clear, Save);
        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            Clear();
            await Reload();
        };
    }

    public static string PermissionText(string key) =>
        Lang.ResourceManager.GetString("Perm_" + key.Replace(".", "_"), Lang.Culture) ?? key;

    private async Task Reload(int? select = null)
    {
        var rows = await _svc.List();
        ListGrid.ItemsSource = rows;
        if (select is not null) ListGrid.SelectedItem = rows.FirstOrDefault(r => r.Id == select);
    }

    private void Clear()
    {
        _current = null;
        Layout.FormTitle = Lang.Form_New;
        TxtName.Text = "";
        foreach (var b in _boxes.Values) { b.IsChecked = false; b.IsEnabled = true; }
        AdminNote.Visibility = Visibility.Collapsed;
        BtnDelete.IsEnabled = false;
        ListGrid.SelectedItem = null;
        Layout.MarkClean();
        TxtName.Focus();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGrid.SelectedItem is not RoleRow r) return;
        _current = r;
        Layout.FormTitle = r.Name;
        TxtName.Text = r.Name;
        foreach (var (key, box) in _boxes)
        {
            box.IsChecked = r.Permissions.Contains(key);
            box.IsEnabled = !r.IsAdmin;
        }
        AdminNote.Visibility = r.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        BtnDelete.IsEnabled = !r.IsSystem;
        Layout.MarkClean();
    }

    private async Task Save()
    {
        var keys = _boxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key).ToList();
        var r = await _svc.Save(_current?.Id ?? 0, TxtName.Text, keys);
        if (!SD.Report(r, Lang.Msg_Saved)) return;
        await Reload(r.Value);
        Layout.MarkClean();
        if (_current?.Id == SD.User.RoleId) SD.Notify(Lang.Msg_PermissionsReloaded);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null || !SD.Confirm(Lang.Ask_Delete)) return;
        if (SD.Report(await _svc.Delete(_current.Id), Lang.Msg_Deleted)) { Clear(); await Reload(); }
    }

    private void New_Click(object sender, RoutedEventArgs e) => Clear();
    private async void Save_Click(object sender, RoutedEventArgs e) => await Save();
}
