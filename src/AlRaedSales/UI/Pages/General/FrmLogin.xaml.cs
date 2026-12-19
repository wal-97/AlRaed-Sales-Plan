using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Themes;
using AlRaedSales.Utils;
using EntityDB.ServicesFolder.UserFolder;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

public partial class FrmLogin : AppWindow
{
    private bool _done;
    private bool _syncing;

    public FrmLogin()
    {
        InitializeComponent();
        // "Remember me": the log name only (never the password), kept in this device's preferences.
        if (SD.Prefs.RememberedLogName is { Length: > 0 } remembered)
        {
            TxtLogName.Text = remembered;
            ChkRemember.IsChecked = true;
        }
        Loaded += (_, _) => { if (TxtLogName.Text.Length > 0) TxtPassword.Focus(); else TxtLogName.Focus(); };
        ThemeManager.Changed += ShowTheme;
        ShowTheme();
        ShowTrial();
        UpdateHints();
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

    // ── theme ──────────────────────────────────────────────────────

    private void ThemeLight_Click(object sender, RoutedEventArgs e) => SetTheme(Utility.ThemeMode.Light);
    private void ThemeDark_Click(object sender, RoutedEventArgs e) => SetTheme(Utility.ThemeMode.Dark);

    /// <summary>The same switch as the main window's: saved in this device's preferences (never by the smoke check).</summary>
    private static void SetTheme(Utility.ThemeMode mode)
    {
        if (SD.Prefs.ThemeMode == mode && ThemeManager.IsDark == (mode == Utility.ThemeMode.Dark)) return;
        SD.Prefs.ThemeMode = mode;
        ThemeManager.ApplySaved(SD.Prefs);
        SD.SavePrefs();
    }

    /// <summary>Fills the circle of the current theme (the brand panel's own colours come from ThemeManager).</summary>
    private void ShowTheme()
    {
        var dark = ThemeManager.IsDark;
        Paint(BtnThemeLight, !dark);
        Paint(BtnThemeDark, dark);

        void Paint(Button button, bool on)
        {
            if (on)
            {
                button.SetResourceReference(BackgroundProperty, "Primary");
                button.SetResourceReference(ForegroundProperty, "Primary.On");
            }
            else
            {
                button.Background = System.Windows.Media.Brushes.Transparent;
                button.SetResourceReference(ForegroundProperty, "Text.Muted");
            }
        }
    }

    // ── fields ─────────────────────────────────────────────────────

    private void LogName_TextChanged(object sender, TextChangedEventArgs e) => UpdateHints();

    /// <summary>The hidden and the shown password are one value: whichever is edited updates the other.</summary>
    private void Password_Changed(object sender, RoutedEventArgs e)
    {
        if (!_syncing)
        {
            _syncing = true;
            TxtPasswordShown.Text = TxtPassword.Password;
            _syncing = false;
        }
        UpdateHints();
    }

    private void PasswordShown_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_syncing)
        {
            _syncing = true;
            TxtPassword.Password = TxtPasswordShown.Text;
            _syncing = false;
        }
        UpdateHints();
    }

    private void UpdateHints()
    {
        HintLogName.Visibility = TxtLogName.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        HintPassword.Visibility = TxtPassword.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool PasswordShown => TxtPasswordShown.Visibility == Visibility.Visible;

    private void ShowPassword_Click(object sender, RoutedEventArgs e) => ShowPassword(!PasswordShown);

    private void ShowPassword(bool show)
    {
        TxtPasswordShown.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TxtPassword.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        IconShowPassword.Kind = show ? "eye-off" : "eye";
        var tip = show ? Lang.Login_HidePassword : Lang.Login_ShowPassword;
        BtnShowPassword.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(BtnShowPassword, tip);
        if (show)
        {
            TxtPasswordShown.Focus();
            TxtPasswordShown.CaretIndex = TxtPasswordShown.Text.Length;
        }
        else TxtPassword.Focus();
    }

    private void Forgot_Click(object sender, RoutedEventArgs e) => DialogWindow.Alert(Lang.Login_ForgotInfo);

    // ── sign in ────────────────────────────────────────────────────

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
                if (PasswordShown) TxtPasswordShown.Focus(); else TxtPassword.Focus();
                return;
            }
            RememberLogName();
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

    private void RememberLogName()
    {
        var keep = ChkRemember.IsChecked == true ? TxtLogName.Text.Trim() : null;
        if (SD.Prefs.RememberedLogName == keep) return;
        SD.Prefs.RememberedLogName = keep;
        SD.SavePrefs();
    }

    protected override void OnClosed(EventArgs e)
    {
        ThemeManager.Changed -= ShowTheme;
        base.OnClosed(e);
        if (!_done) Application.Current.Shutdown();
    }
}
