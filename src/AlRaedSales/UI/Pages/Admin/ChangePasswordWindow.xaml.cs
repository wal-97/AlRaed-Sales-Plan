using System.Windows;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.Admin;

/// <summary>The signed-in user changes their own password (from the user menu in the title bar).</summary>
public partial class ChangePasswordWindow : AppWindow
{
    public ChangePasswordWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => TxtCurrent.Focus();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (TxtNew.Password != TxtConfirm.Password)
        {
            ShowError(Lang.Err_PasswordMismatch);
            return;
        }
        BtnSave.IsEnabled = false;
        try
        {
            var r = await SD.Get<UserDataServices>().ChangeOwnPassword(TxtCurrent.Password, TxtNew.Password);
            if (!r.IsOk)
            {
                ShowError(UiText.For(r));
                return;
            }
            SD.Notify(Lang.Msg_PasswordChanged, NotifyKind.Success);
            DialogResult = true;
        }
        finally { BtnSave.IsEnabled = true; }
    }

    private void ShowError(string text)
    {
        TxtError.Text = text;
        TxtError.Visibility = Visibility.Visible;
    }
}
