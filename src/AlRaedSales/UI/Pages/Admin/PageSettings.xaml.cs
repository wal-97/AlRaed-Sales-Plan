using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Themes;
using AlRaedSales.Utils;
using Domain.Security;
using Domain.Models;
using EntityDB.ServicesFolder;
using EntityDB.ServicesFolder.MasterFolder;
using Utility;
using Utility.Properties.Langs;
using ThemeMode = Utility.ThemeMode;

namespace AlRaedSales.UI.Pages.Admin;

/// <summary>
/// Appearance preferences of this machine (design system §5.7): eight presets, a HEX field applied once it
/// holds six valid digits, light / dark / system mode, automatic menu collapse, and reset. Changes apply at
/// once and are saved; they are personal, so the page needs no permission.
/// </summary>
public partial class PageSettings : UserControl
{
    private bool _loading;

    public PageSettings()
    {
        InitializeComponent();
        foreach (var hex in PrimaryShades.Presets)
        {
            var swatch = new RadioButton { GroupName = "primary", Tag = hex, Background = ThemeManager.SwatchBrush(hex), ToolTip = hex };
            swatch.SetResourceReference(StyleProperty, "Swatch");
            swatch.Checked += (_, _) => { if (!_loading) Apply((string)swatch.Tag); };
            Swatches.Children.Add(swatch);
        }
        Loaded += async (_, _) =>
        {
            Show();
            var admin = SD.User.Has(Permissions.SettingsManage);
            BackupCard.Visibility = StoreCard.Visibility = ConnectionCard.Visibility = ActivationCard.Visibility = admin ? Visibility.Visible : Visibility.Collapsed;
            ShowAutoBackup();
            ShowConnection();
            ShowLicense();
            if (admin) await ShowStore();
        };
    }

    private string? _lastBackup;

    /// <summary>The schedule of this machine (off, daily, weekly) and when it last ran.</summary>
    private void ShowAutoBackup()
    {
        var s = LocalSettings.Load();
        _loading = true;
        CmbAutoBackup.ItemsSource = new[]
        {
            new Choice<int>(0, Lang.AutoBackup_Off), new Choice<int>(1, Lang.AutoBackup_Daily), new Choice<int>(7, Lang.AutoBackup_Weekly),
        };
        CmbAutoBackup.SelectedValue = AutoBackup.Choices.Contains(s.AutoBackupDays) ? s.AutoBackupDays : 0;
        CmbAutoBackupKeep.ItemsSource = AutoBackup.KeepChoices.Select(n => new Choice<int>(n, string.Format(Lang.AutoBackup_KeepCopies, n))).ToList();
        CmbAutoBackupKeep.SelectedValue = AutoBackup.KeepChoices.Contains(s.AutoBackupKeep) ? s.AutoBackupKeep : 7;
        TxtAutoBackupFolder.Text = s.AutoBackupFolder ?? "";
        _loading = false;
        TxtLastAutoBackup.Text = s.LastAutoBackup is { } at
            ? string.Format(Lang.AutoBackup_Last, at.ToString("yyyy/MM/dd HH:mm", AppCulture.Culture)) : "";
    }

    private void AutoBackupKeep_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Headless.Active || CmbAutoBackupKeep.SelectedValue is not int keep) return;
        LocalSettings.Update(s => s.AutoBackupKeep = keep);
        SD.Notify(Lang.Msg_Saved, NotifyKind.Success);
    }

    private void AutoBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Exporter.AskFolder(TxtAutoBackupFolder.Text) is not { } folder) return;
        TxtAutoBackupFolder.Text = folder;
        SaveAutoBackupFolder();
    }

    private void AutoBackupFolder_LostFocus(object sender, RoutedEventArgs e) => SaveAutoBackupFolder();

    /// <summary>Keeps the typed or chosen folder for this machine (empty: the server's backup folder).</summary>
    private void SaveAutoBackupFolder()
    {
        if (_loading || Headless.Active) return;
        var folder = string.IsNullOrWhiteSpace(TxtAutoBackupFolder.Text) ? null : TxtAutoBackupFolder.Text.Trim();
        if (folder == LocalSettings.Load().AutoBackupFolder) return;
        LocalSettings.Update(s => s.AutoBackupFolder = folder);
        SD.Notify(Lang.Msg_Saved, NotifyKind.Success);
    }

    private async void AutoBackupNow_Click(object sender, RoutedEventArgs e)
    {
        // The smoke check never writes this machine's settings, and a scheduled copy writes the time it ran.
        if (Headless.Active) { SD.Notify(Lang.Msg_AutoBackupStarted, NotifyKind.Info); return; }
        SaveAutoBackupFolder();
        BtnAutoBackupNow.IsEnabled = false;
        try
        {
            SD.Notify(Lang.Msg_AutoBackupStarted, NotifyKind.Info);
            if (await AutoBackup.RunNow()) ShowAutoBackup();
        }
        finally { BtnAutoBackupNow.IsEnabled = true; }
    }

    private void AutoBackup_Changed(object sender, SelectionChangedEventArgs e)
    {
        // The smoke check never writes this machine's settings.
        if (_loading || Headless.Active || CmbAutoBackup.SelectedValue is not int days) return;
        LocalSettings.Update(s => s.AutoBackupDays = days);
        SD.Notify(Lang.Msg_Saved, NotifyKind.Success);
    }

    /// <summary>The saved connection of this machine as stored (not a database override from the environment).</summary>
    private void ShowConnection()
    {
        var s = LocalSettings.Load();
        _loading = true;
        CmbConnMode.ItemsSource = ConnectionChoices.Modes();
        TxtConnServer.IsReadOnly = false;
        TxtConnServer.Text = s.Server;
        TxtConnDatabase.Text = s.Database;
        CmbConnMode.SelectedValue = s.Mode;
        _loading = false;
        ConnMode_Changed(CmbConnMode, null);
    }

    private void ConnMode_Changed(object sender, SelectionChangedEventArgs? e)
    {
        if (_loading) return;
        ConnectionChoices.ShowMode(CmbConnMode, TxtConnServer, TxtConnHint, LocalSettings.Load().Server);
    }

    /// <summary>Saves the mode, server and database, then restarts so the startup screen connects (and migrates) anew.</summary>
    private void SaveConnection_Click(object sender, RoutedEventArgs e)
    {
        var mode = CmbConnMode.SelectedValue is DbConnectionMode m ? m : DbConnectionMode.SqlServer;
        var server = mode == DbConnectionMode.LocalDb ? TxtConnServer.Tag as string ?? LocalSettings.Load().Server : TxtConnServer.Text.Trim();
        var database = TxtConnDatabase.Text.Trim();
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(database))
        {
            SD.Notify(Lang.Err_ServerDatabaseRequired, NotifyKind.Error);
            return;
        }
        // The smoke check never writes this machine's settings nor restarts.
        if (Headless.Active || !SD.Confirm(Lang.Ask_ConnectionRestart)) return;
        LocalSettings.Update(s =>
        {
            s.Mode = mode;
            s.Server = server.Trim();
            s.Database = database;
        });
        if (Environment.ProcessPath is { } exe) System.Diagnostics.Process.Start(exe);
        Application.Current.Shutdown();
    }

    private void ShowLicense()
    {
        TxtLicenseMachine.Text = LicenseGate.MachineCode;
        TxtLicenseState.Text = LicenseGate.Activated ? Lang.Activation_Done
            : LicenseGate.Trial is { } t ? (t.Expired ? Lang.Trial_Expired : string.Format(Lang.Trial_DaysLeft, t.DaysLeft)) : "";
        BtnActivate.Visibility = LicenseGate.Activated ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (Headless.Active) return;
        new UI.Pages.General.FrmActivation(atStartup: false) { Owner = Window.GetWindow(this) }.ShowDialog();
        ShowLicense();
    }

    private async Task ShowStore()
    {
        var store = await SD.Get<StoreProfileDataServices>().Get();
        TxtStoreName.Text = store.Name;
        TxtStorePhone.Text = store.Phone ?? "";
        TxtStoreAddress.Text = store.Address ?? "";
        TxtStoreFooter.Text = store.InvoiceFooter ?? "";
        ChkRefuseCredit.IsChecked = store.RefuseOverCreditLimit;
        ShowLogo(store.Logo);
    }

    private byte[]? _logo;

    private void ShowLogo(byte[]? logo)
    {
        _logo = logo is { Length: > 0 } ? logo : null;
        ImgLogo.Source = _logo is null ? null : Picture(_logo);
        IcoNoLogo.Visibility = _logo is null ? Visibility.Visible : Visibility.Collapsed;
        BtnRemoveLogo.IsEnabled = _logo is not null;
    }

    /// <summary>Picks the logo (PNG or JPEG up to 512 KB); it is stored with the shop when Save is pressed.</summary>
    private void ChooseLogo_Click(object sender, RoutedEventArgs e)
    {
        if (Exporter.AskOpenPath(Lang.Dlg_LogoFilter) is not { } path) return;
        byte[] data;
        try { data = System.IO.File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            SD.Notify(Lang.Err_FileRead, NotifyKind.Error);
            return;
        }
        if (data.Length == 0 || !StoreProfileDataServices.IsLogo(data))
        {
            SD.Notify(Lang.Err_LogoInvalid, NotifyKind.Error);
            return;
        }
        ShowLogo(data);
    }

    private void RemoveLogo_Click(object sender, RoutedEventArgs e) => ShowLogo(null);

    private static System.Windows.Media.Imaging.BitmapImage? Picture(byte[] data)
    {
        try
        {
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new System.IO.MemoryStream(data);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or System.IO.IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private async void SaveStore_Click(object sender, RoutedEventArgs e)
    {
        BtnSaveStore.IsEnabled = false;
        try
        {
            var r = await SD.Get<StoreProfileDataServices>().Save(new StoreProfile
            {
                Name = TxtStoreName.Text, Phone = TxtStorePhone.Text, Address = TxtStoreAddress.Text, InvoiceFooter = TxtStoreFooter.Text,
                Logo = _logo, RefuseOverCreditLimit = ChkRefuseCredit.IsChecked == true,
            });
            if (!SD.Report(r)) return;
            SD.Main?.RefreshStore();
            SD.Notify(Lang.Msg_Saved, NotifyKind.Success);
        }
        finally { BtnSaveStore.IsEnabled = true; }
    }

    private void DirectPrint_Click(object sender, RoutedEventArgs e)
    {
        PrinterPanel.IsEnabled = ChkDirectPrint.IsChecked == true;
        if (_loading || Headless.Active) return;
        SD.Prefs.DirectPrint = ChkDirectPrint.IsChecked == true;
        SD.SavePrefs();
    }

    private void Printer_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Headless.Active || CmbPrinter.SelectedItem is not Choice<string?> printer) return;
        SD.Prefs.PrinterName = printer.Value;
        SD.SavePrefs();
    }

    /// <summary>A short page with the shop and today's date, to check the printer and the paper before real documents.</summary>
    private void TestPrint_Click(object sender, RoutedEventArgs e) =>
        Printing.Open(Printing.TableHtml(Lang.Btn_TestPrint, DateTime.Now.ToString("yyyy/MM/dd HH:mm", AppCulture.Culture),
            [Lang.Lbl_Printer, Lang.Settings_Paper],
            [[(CmbPrinter.SelectedItem as Choice<string?>)?.Text ?? "", EnumText.For(SD.Prefs.PaperSize)]]));

    private void Paper_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SD.Prefs.PaperSize = sender == PaperReceipt ? PaperSize.Receipt80 : PaperSize.A4;
        SD.SavePrefs();
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        BtnBackup.IsEnabled = BtnRestore.IsEnabled = false;
        try
        {
            var r = await SD.Get<BackupService>().Backup();
            if (!SD.Report(r)) return;
            _lastBackup = r.Value;
            TxtLastBackup.Text = r.Value;
            DialogWindow.Alert(string.Format(Lang.Msg_BackupDone, r.Value), DialogKind.Success);
        }
        finally { BtnBackup.IsEnabled = BtnRestore.IsEnabled = true; }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var svc = SD.Get<BackupService>();
        var suggestion = _lastBackup ?? await svc.DefaultFolder();
        var file = DialogWindow.Prompt(Lang.Btn_Restore, Lang.Ask_RestoreFile, suggestion, ltr: true);
        if (file is null || !DialogWindow.ConfirmDanger(Lang.Ask_Restore)) return;
        BtnBackup.IsEnabled = BtnRestore.IsEnabled = false;
        try
        {
            var r = await svc.Restore(file);
            if (!SD.Report(r)) return;
            // The restored database may be older: restart so migrations run and everyone signs in again.
            DialogWindow.Alert(string.Format(Lang.Msg_RestoreDone, r.Value), DialogKind.Success);
            if (Environment.ProcessPath is { } exe) System.Diagnostics.Process.Start(exe);
            Application.Current.Shutdown();
        }
        finally { BtnBackup.IsEnabled = BtnRestore.IsEnabled = true; }
    }

    private void Show()
    {
        _loading = true;
        var p = SD.Prefs;
        foreach (RadioButton s in Swatches.Children) s.IsChecked = string.Equals((string)s.Tag, p.PrimaryColor, StringComparison.OrdinalIgnoreCase);
        TxtHex.Text = p.PrimaryColor;
        HexPreview.Background = ThemeManager.SwatchBrush(p.PrimaryColor);
        (p.ThemeMode switch { ThemeMode.Dark => ModeDark, ThemeMode.System => ModeSystem, _ => ModeLight }).IsChecked = true;
        ChkAutoNav.IsChecked = p.NavCollapsed is null;
        (p.PaperSize == PaperSize.Receipt80 ? PaperReceipt : PaperA4).IsChecked = true;
        ChkDirectPrint.IsChecked = p.DirectPrint;
        var printers = new List<Choice<string?>> { new(null, Lang.Printer_Default) };
        printers.AddRange(DirectPrinter.Printers().Select(n => new Choice<string?>(n, n)));
        CmbPrinter.ItemsSource = printers;
        CmbPrinter.SelectedValue = printers.Any(x => x.Value == p.PrinterName) ? p.PrinterName : null;
        if (CmbPrinter.SelectedIndex < 0) CmbPrinter.SelectedIndex = 0;
        PrinterPanel.IsEnabled = p.DirectPrint;
        _loading = false;
    }

    private void Apply(string hex)
    {
        if (!Rgb.TryParse(hex, out var rgb)) return;
        SD.Prefs.PrimaryColor = rgb.Hex;
        ThemeManager.ApplySaved(SD.Prefs);
        SD.SavePrefs();
        Show();
    }

    private void Hex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var digits = TxtHex.Text.Trim().TrimStart('#');
        if (digits.Length == 6 && Rgb.TryParse(digits, out _)) Apply(digits);
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SD.Prefs.ThemeMode = sender == ModeDark ? ThemeMode.Dark : sender == ModeSystem ? ThemeMode.System : ThemeMode.Light;
        ThemeManager.ApplySaved(SD.Prefs);
        SD.SavePrefs();
    }

    private void AutoNav_Click(object sender, RoutedEventArgs e)
    {
        SD.Prefs.NavCollapsed = ChkAutoNav.IsChecked == true ? null : false;
        SD.SavePrefs();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        SD.Prefs.PrimaryColor = PrimaryShades.DefaultHex;
        SD.Prefs.ThemeMode = ThemeMode.Light;
        SD.Prefs.NavCollapsed = null;
        ThemeManager.ApplySaved(SD.Prefs);
        SD.SavePrefs();
        Show();
    }
}
