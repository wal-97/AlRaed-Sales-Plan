using System.Windows;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.UserFolder;

namespace AlRaedSales.UI.Pages.General;

public partial class FrmLogin : AppWindow
{
    private bool _done;

    public FrmLogin()
    {
        InitializeComponent();
        Loaded += (_, _) => TxtLogName.Focus();
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Text = "";
        BtnLogin.IsEnabled = false;
        try
        {
            var r = await SD.Get<UserDataServices>().SignIn(TxtLogName.Text, TxtPassword.Password);
            if (!r.IsOk)
            {
                TxtError.Text = UiText.For(r);
                TxtPassword.Clear();
                TxtPassword.Focus();
                return;
            }
            // Build and show the main window first; only then may closing this one not end the app.
            var main = new MainWindow();
            main.Show();
            _done = true;
            Close();
        }
        finally
        {
            BtnLogin.IsEnabled = true;
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (!_done) Application.Current.Shutdown();
    }
}
