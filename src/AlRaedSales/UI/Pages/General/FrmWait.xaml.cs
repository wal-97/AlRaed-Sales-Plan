using System.Windows;
using System.Windows.Controls;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using EntityDB.ContextFolder;
using EntityDB.HostBuilders;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

/// <summary>
/// Startup: connect to the server, build the host, apply migrations (which seed on first run),
/// then route to first-admign-in. Any failure shows the error and lets the user
/// fix the server / database and retry; nothing proceeds past a failed step.
/// </summary>
public partial class FrmWait : AppWindow
{
    private LocalSettings _settings = LocalSettings.Load();

    public FrmWait()
    {
        InitializeComponent();
        CmbMode.ItemsSource = ConnectionChoices.Modes();
        Loaded += async (_, _) => await Start();
    }

    private async Task Start()
    {
        PanelError.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        try
        {
            TxtStatus.Text = Lang.Status_Connecting;
            var server = _settings.EffectiveServer;
            await Task.Run(async () =>
            {
                await using var cn = new SqlConnection(LocalSettings.Build(server, "master"));
                await cn.OpenAsync();
            });

            TxtStatus.Text = Lang.Status_Migrating;
            if (SD.Host is not null) { await SD.Host.StopAsync(); SD.Host.Dispose(); }
            var cs = _settings.ConnectionString;
            SD.Host = new HostBuilder().ConfigureServices(s => s.AddAlRaedData(cs)).Build();
            await SD.Host.StartAsync();

            await using (var db = SD.Get<AppDbContextFactory>().Create())
            {
                db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
                await db.Database.MigrateAsync();
            }

            // First run: the default administrator (1 / 1) is created, then sign-in as always.
            await SD.Get<UserDataServices>().EnsureDefaultAdmin(Lang.DefaultAdminName);
            new FrmLogin().Show();
            Close();
        }
        catch (Exception ex)
        {
            // Any startup failure must end on the error panel, never on a spinner that keeps turning.
            ErrorLog.Write(ex);
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        Progress.Visibility = Visibility.Collapsed;
        TxtStatus.Text = Lang.Status_Failed;
        TxtError.Text = message;
        TxtServer.IsReadOnly = false;
        TxtServer.Text = _settings.Server;
        TxtDatabase.Text = _settings.Database;
        CmbMode.SelectedValue = _settings.Mode;
        Mode_Changed(CmbMode, null);
        PanelError.Visibility = Visibility.Visible;
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        var mode = CmbMode.SelectedValue is DbConnectionMode m ? m : DbConnectionMode.SqlServer;
        var server = mode == DbConnectionMode.LocalDb ? _settings.Server : TxtServer.Text.Trim();
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(TxtDatabase.Text)) return;
        // Keep the other saved preferences (appearance); only the connection changes here.
        _settings.Mode = mode;
        _settings.Server = server;
        _settings.Database = TxtDatabase.Text.Trim();
        // With the ALRAED_DATABASE override active, the shown name is the override: do not persist it.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALRAED_DATABASE"))) _settings.Save();
        await Start();
    }

    /// <summary>LocalDB has one fixed server on this machine: the field shows it and cannot be edited.</summary>
    private void Mode_Changed(object sender, SelectionChangedEventArgs? e) =>
        ConnectionChoices.ShowMode(CmbMode, TxtServer, TxtModeHint, _settings.Server);

    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (Application.Current.Windows.Count == 0) Application.Current.Shutdown();
    }
}
