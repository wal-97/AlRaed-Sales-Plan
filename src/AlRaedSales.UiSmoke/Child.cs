using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AlRaedSales.Themes;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.UI.Pages.General;
using AlRaedSales.Utils;
using EntityDB.ContextFolder;
using EntityDB.HostBuilders;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UiSmoke;

public sealed record Failure(string Screen, string Kind, string Message);

/// <summary>
/// The child process: runs the real UI on the hidden desktop through its real paths (sign-in window, menu,
/// tabs, sign-out), captures every screen and records every dialog, error toast, exception and binding error.
/// </summary>
internal sealed class Child(string desktop, string connection, string outDir, int parentPid)
{
    private readonly List<Failure> _failures = [];
    private readonly List<string> _shots = [];
    private string _screen = "startup";

    public int Run()
    {
        // Before any window: this process must be on the hidden desktop, or it stops here.
        var actual = HiddenDesktop.CurrentName();
        if (actual != desktop)
        {
            File.WriteAllText(Path.Combine(outDir, "report.json"), "");
            return 3;
        }
        WatchParent();

        Assembly.SetEntryAssembly(typeof(App).Assembly);
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        var app = new App();
        app.InitializeComponent();
        Headless.Report = (kind, message) => Fail(kind, message);
        app.ConfigureUi(new UiPreferences()); // defaults: the user's saved preferences are never read

        Dispatcher.CurrentDispatcher.UnhandledException += (_, e) => { Fail("exception", e.Exception.ToString()); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { Fail("exception", e.Exception.ToString()); e.SetObserved(); };
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingListener(m => Fail("binding", m)));

        var finished = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            try { await Sequence(); }
            catch (Exception ex) { Fail("aborted", ex.ToString()); }
            finally { finished = true; Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        Dispatcher.Run();
        // The application shut itself down (a window closed outside its normal path) before the last screen:
        // without this the report would look clean with screens missing.
        if (!finished) Fail("aborted", "the UI shut down before the sequence finished");
        WriteReport();
        return 0;
    }

    private async Task Sequence()
    {
        At("database");
        SD.Host = new HostBuilder().ConfigureServices(s => s.AddAlRaedData(connection)).Build();
        await SD.Host.StartAsync();
        await using (var db = SD.Get<AppDbContextFactory>().Create())
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
            await db.Database.MigrateAsync();
        }
        // As FrmWait does on first run: the default administrator, then the sign-in window.
        await SD.Get<UserDataServices>().EnsureDefaultAdmin(Lang.DefaultAdminName);

        await SignIn(UserDataServices.DefaultLogName, UserDataServices.DefaultPassword, "admin");

        At("seed");
        var data = new SmokeData();
        await data.Seed();

        foreach (var (theme, hex, mode) in new[] { ("light", PrimaryShades.DefaultHex, Utility.ThemeMode.Light), ("dark", PrimaryShades.Presets.ElementAt(3), Utility.ThemeMode.Dark) })
        {
            ThemeManager.Apply(hex, mode); // never saved
            await Settle(400);
            await Screen($"{theme}/admin-quick-access", () =>
            {
                SD.Main!.OpenPage(SM.QuickAccess);
                return Task.CompletedTask;
            });
            foreach (var item in SM.Visible(SD.User.Has).SelectMany(s => s.Items).Where(i => i.IsReady).DistinctBy(i => i.Key))
                await Screen($"{theme}/admin-{item.Key}", () => { SD.Main!.OpenPage(item); return Task.CompletedTask; });
            await Screen($"{theme}/admin-doc-sale", () => SD.Main!.OpenDocument(DocumentType.Sale, data.PostedSale));
            await Screen($"{theme}/admin-doc-receipt", () => SD.Main!.OpenDocument(DocumentType.Receipt, data.PostedReceipt));
        }

        ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Light);
        At("sign-out");
        typeof(MainWindow).GetMethod("SignOut", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(SD.Main, null);
        await SignIn(SmokeData.CashierLogName, SmokeData.CashierPassword, "cashier");
        await Screen("light/cashier-cashier", () => { SD.Main!.OpenPage(SM.Find("cashier")!); return Task.CompletedTask; });
    }

    /// <summary>The sign-in window as the user sees it: typed credentials and the sign-in button.</summary>
    private async Task SignIn(string logName, string password, string role)
    {
        At($"light/{role}-login");
        var login = Application.Current.Windows.OfType<FrmLogin>().FirstOrDefault();
        if (login is null) { login = new FrmLogin(); login.Show(); }
        await Until(() => login.IsLoaded, 10_000);
        await Settle(400);
        Shot(login, $"light/{role}-login");
        login.TxtLogName.Text = logName;
        login.TxtPassword.Password = password;
        login.BtnLogin.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        At($"light/{role}-home");
        if (!await Until(() => SD.Main is { IsLoaded: true }, 30_000)) throw new InvalidOperationException($"{role}: main window did not open");
        SD.Main!.WindowState = WindowState.Normal;
        SD.Main.Width = 1440;
        SD.Main.Height = 900;
        await Settle(800);
        Shot(SD.Main, $"light/{role}-home");
    }

    /// <summary>Opens a screen in its tab, waits for its data, captures the window, and closes the tab.</summary>
    private async Task Screen(string name, Func<Task> open)
    {
        At(name);
        // A screen that throws while opening (a broken page) is that screen's failure, not the end of the run.
        var opened = true;
        try { await open(); }
        catch (Exception ex) { opened = false; Fail("exception", ex.ToString()); }
        if (opened && SD.Main!.CurrentPage is PageDocument document
            && !await Until(() => document.IsReady, 15_000))
        {
            opened = false;
            Fail("timeout", "document screen did not finish loading");
        }
        await Settle(1_000);
        if (opened) Shot(SD.Main!, name);
        if (SD.Main!.Tabs.SelectedItem is TabItem { Tag: NavItem n } tab && n.Key != SM.Home.Key) SD.Main.Tabs.Items.Remove(tab);
        await Settle(100);
    }

    private static readonly System.Text.RegularExpressions.Regex TypeName =
        new(@"\b(?:Domain|EntityDB|Utility|AlRaedSales|System)\.[A-Za-z_.]*[A-Z]\w*\b|\w+\.(?:Models|Posting)\.\w+");

    private void Shot(FrameworkElement element, string name)
    {
        // A shown text that is a .NET type name means an object was displayed without its display member.
        foreach (var text in Texts(element).Distinct())
            if (TypeName.IsMatch(text)) Fail("type-name", $"shown text is a type name: {text}");

        var path = Path.Combine(outDir, name.Replace('/', Path.DirectorySeparatorChar) + ".png");
        if (Capture.Save(element, path)) _shots.Add(name);
        else Fail("blank", $"empty capture: {path}");
    }

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        if (root is TextBlock { Text.Length: > 0 } tb && tb.IsVisible) yield return tb.Text;
        if (root is TextBox { Text.Length: > 0 } box && box.IsVisible) yield return box.Text;
        for (var i = 0; i < count; i++)
            foreach (var t in Texts(System.Windows.Media.VisualTreeHelper.GetChild(root, i)))
                yield return t;
    }

    private void At(string screen)
    {
        _screen = screen;
        File.WriteAllText(Path.Combine(outDir, "progress.txt"), screen);
    }

    private void Fail(string kind, string message)
    {
        lock (_failures) _failures.Add(new Failure(_screen, kind, message.Trim()));
    }

    private void WriteReport()
    {
        lock (_failures)
            File.WriteAllText(Path.Combine(outDir, "report.json"),
                JsonSerializer.Serialize(new { Shots = _shots, Failures = _failures }, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Lets queued work (data loads, layout, rendering) run for at least the given time.</summary>
    private static async Task Settle(int ms)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            await Task.Delay(50);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        } while (sw.ElapsedMilliseconds < ms);
    }

    private static async Task<bool> Until(Func<bool> condition, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > ms) return false;
            await Task.Delay(50);
        }
        return true;
    }

    /// <summary>The child never outlives the parent that watches it.</summary>
    private void WatchParent()
    {
        new Thread(() =>
        {
            try { Process.GetProcessById(parentPid).WaitForExit(); } catch (ArgumentException) { }
            Environment.Exit(9);
        }) { IsBackground = true }.Start();
    }

    private sealed class BindingListener(Action<string> report) : TraceListener
    {
        private string _pending = "";
        public override void Write(string? message) => _pending += message;
        public override void WriteLine(string? message) { report(_pending + message); _pending = ""; }
    }
}
