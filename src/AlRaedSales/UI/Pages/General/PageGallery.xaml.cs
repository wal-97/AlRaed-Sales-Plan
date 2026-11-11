using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

/// <summary>DEBUG-only gallery of the design system (acceptance item 2 screenshots).</summary>
public partial class PageGallery : UserControl
{
    private static readonly string[] Icons =
    [
        "home", "box", "cart", "truck", "calendar", "receipt", "wallet", "chart", "shield", "plus", "save", "trash", "edit",
        "printer", "download", "search", "refresh", "close", "filter", "check", "user", "users", "settings", "moon", "sun",
        "help", "logout", "menu", "layers", "building", "warehouse", "key", "currency", "info", "alert", "error", "success",
        "barcode", "inbox", "tag", "palette", "lock", "database", "keyboard", "sidebar",
    ];

    public PageGallery()
    {
        InitializeComponent();
        SampleCombo.ItemsSource = new[] { Lang.None, Lang.Gallery_Sample, Lang.Nav_Products, Lang.Nav_Warehouses };
        SampleDate.SelectedDate = DateTime.Today;
        SampleList.ItemsSource = new[] { Lang.Nav_Customers, Lang.Nav_Suppliers, Lang.Nav_CashBoxes, Lang.Nav_Expenses };
        SampleList.SelectedIndex = 1;
        SampleGrid.ItemsSource = Enumerable.Range(1, 12)
            .Select(i => new { Name = $"{Lang.Gallery_Sample} {i}", Code = $"62810000{i:00000}", Price = i * 1250m }).ToList();
        SampleGrid.SelectedIndex = 2;
        SamplePager.SetTotal(437);
        foreach (var name in Icons)
        {
            var cell = new StackPanel { Width = 84, Margin = new Thickness(0, 0, 8, 12) };
            var icon = new Icon { Kind = name, Size = 24, HorizontalAlignment = HorizontalAlignment.Center };
            icon.SetResourceReference(ForegroundProperty, "Text.Primary");
            var label = new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            label.SetResourceReference(StyleProperty, "Text.Caption");
            cell.Children.Add(icon);
            cell.Children.Add(label);
            IconWrap.Children.Add(cell);
        }
    }

    private void DlgInfo_Click(object sender, RoutedEventArgs e) => DialogWindow.Alert(Lang.Gallery_Sample);
    private void DlgDanger_Click(object sender, RoutedEventArgs e) => DialogWindow.ConfirmDanger(Lang.Ask_Delete);
    private void ToastOk_Click(object sender, RoutedEventArgs e) => SD.Notify(Lang.Msg_Saved, NotifyKind.Success);
    private void ToastErr_Click(object sender, RoutedEventArgs e) => SD.Notify(Lang.Err_InUse, NotifyKind.Error);

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnMenu, Placement = PlacementMode.Bottom };
        var a = new MenuItem { Header = Lang.Btn_Print, InputGestureText = "Ctrl+P" };
        Ui.SetIcon(a, "printer");
        var b = new MenuItem { Header = Lang.Btn_Export };
        Ui.SetIcon(b, "download");
        menu.Items.Add(a);
        menu.Items.Add(b);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = Lang.Btn_Delete, IsEnabled = false });
        menu.IsOpen = true;
    }
}
