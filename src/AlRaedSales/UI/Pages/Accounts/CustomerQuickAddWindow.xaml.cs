using System.Windows;
using AlRaedSales.Controls;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Accounts;

public partial class CustomerQuickAddWindow : AppWindow
{
    public string CustomerName => TxtName.Text.Trim();
    public string? CustomerPhone => string.IsNullOrWhiteSpace(TxtPhone.Text) ? null : TxtPhone.Text.Trim();
    public string? CustomerAddress => string.IsNullOrWhiteSpace(TxtAddress.Text) ? null : TxtAddress.Text.Trim();

    public CustomerQuickAddWindow() => InitializeComponent();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtName.Text))
        {
            TxtError.Text = Lang.Err_NameRequired;
            TxtError.Visibility = Visibility.Visible;
            TxtName.Focus();
            return;
        }

        DialogResult = true;
    }
}
