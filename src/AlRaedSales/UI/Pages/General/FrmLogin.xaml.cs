using System.Windows;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

public partial class FrmLogin : AppWindow
{
    private bool _done;

    public FrmLogin()
    {
        InitializeComponent();
        Loaded += (_, _) => TxtLogName.Focus();
        ShowTrial();
    }

    /// <summary>In the trial, the days left under the sign-in, with a way to activate; nothing once activated.</summary>
    private void ShowTrial()
    {
        var trial = LicenseGate.Activated ? null : LicenseGate.Trial;
        PanelTrial.Visibility = trial is { Expired: false } ? Visibility.Visible : Visibility.Collapsed;
        if (trial is not null) TxtTrial.Text = string.Format(Lang.Trial_DaysLeft, trial.DaysLeft);
    }

    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        new FrmActivation(atStartup: false) { Owner = this }.ShowDialog();
        ShowTrial();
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
