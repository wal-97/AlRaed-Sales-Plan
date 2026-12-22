using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AlRaedSales.Controls;
using AlRaedSales.Themes;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.UI.Pages.General;
using AlRaedSales.Utils;
using EntityDB.ContextFolder;
using EntityDB.HostBuilders;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Domain.Models;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.UiSmoke;

public sealed record Failure(string Screen, string Kind, string Message);

/// <summary>
/// The child process: runs the real UI on the hidden desktop through its real paths (sign-in window, menu,
/// tabs, sign-out), captures every screen and records every dialog, error toast, exception and binding error.
/// </summary>
internal sealed partial class Child(string desktop, string connection, string outDir, int parentPid)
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
        Headless.FileDir = Path.Combine(outDir, "files"); // exports and printouts land here, not in a dialog or a browser
        if (Directory.Exists(Headless.FileDir)) Directory.Delete(Headless.FileDir, true);
        Directory.CreateDirectory(Headless.FileDir);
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
            await Screen($"{theme}/admin-statement-main-box", () => ShowMainBoxStatement(false));
            await Screen($"{theme}/admin-statement-type-summary", () => ShowMainBoxStatement(true));
            await Screen($"{theme}/admin-report-stock-alerts", () => ShowReport("rep-stock", AlRaedSales.UI.Pages.Reports.ReportKind.StockAlerts));
            await Screen($"{theme}/admin-report-cashbox-day", () => ShowReport("rep-accounts", AlRaedSales.UI.Pages.Reports.ReportKind.CashBoxDay));
            await Screen($"{theme}/admin-report-audit", () => ShowReport("audit", AlRaedSales.UI.Pages.Reports.ReportKind.Audit));
            await Screen($"{theme}/admin-report-sales-detailed", ShowDetailedSales);
            foreach (var (tab, index) in new[] { ("expiry", 2), ("alerts", 3), ("other", 4) })
                await Screen($"{theme}/admin-product-{tab}", () => ShowProductTab(index));
        }

        // The rest is named "light": back to the light theme and the default colour after the dark round.
        ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Light);
        await Settle(400);
        await Screen("light/admin-product-search", async () =>
        {
            SD.Main!.OpenPage(SM.Find("sale")!);
            var page = SD.Main.CurrentPage as PageDocument ?? throw new InvalidOperationException("sale page did not open");
            if (!await Until(() => page.IsReady, 15_000)) throw new InvalidOperationException("sale page did not finish loading");
            var picker = page.FindName("ProductPicker") as ProductSearchPicker
                ?? throw new InvalidOperationException("product picker was not found");
            picker.FocusSearch();
            var searchBox = picker.FindName("SearchBox") as TextBox
                ?? throw new InvalidOperationException("product search field was not found");
            searchBox.Text = "شاي";
            if (!await Until(() => picker.IsPopupOpen, 10_000)) throw new InvalidOperationException("product search results did not open");
            await Settle(400);
            var results = picker.FindName("PopupBorder") as FrameworkElement
                ?? throw new InvalidOperationException("product search results panel was not found");
            // The popup's own root, as the screen shows it: the panel alone renders mirrored (its right-to-left flip
            // is applied by the root above it).
            var root = (DependencyObject)results;
            while (System.Windows.Media.VisualTreeHelper.GetParent(root) is { } up) root = up;
            Shot(root as FrameworkElement ?? results, "light/admin-product-search-results");
        });
        await Screen("light/admin-customer-input", () => ExerciseCustomerInput(data));
        await Screen("light/admin-stock-buttons", () => ExerciseStock(data));
        await Screen("light/admin-store-cycle", () => ExerciseStoreCycle(data));
        await Screen("light/admin-sales-buttons", () => ExerciseSales(data));
        await Screen("light/admin-purchase-buttons", () => ExercisePurchases(data));
        await Screen("light/admin-return-buttons", () => ExerciseReturns(data));
        await Screen("light/admin-voucher-buttons", () => ExerciseVouchers(data));
        await Screen("light/admin-report-buttons", () => ExerciseReports(data));
        await Screen("light/admin-addition-buttons", () => ExerciseAdditions(data));
        await Screen("light/admin-settings-connection", ExerciseConnection);
        await Screen("light/admin-settings-activation", ExerciseActivation);
        await Screen("light/admin-layout-buttons", () => ExerciseDocumentLayout(data));
        await Screen("light/admin-workflows", () => ExerciseWorkflows(data));
        WriteButtonTable();
        WriteWorkflowTable();
        WriteDesignTable();
        WriteLookTable();

        ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Light);
        At("sign-out");
        // Names the tab with unsaved changes (the sign-out would ask about it as a dialog).
        foreach (var tab in SD.Main!.Tabs.Items.OfType<TabItem>().Where(t => t.Content is IDirtyAware { IsDirty: true }))
            Fail("dirty", $"unsaved changes left in tab '{tab.Header}' ({tab.Content.GetType().Name})");
        typeof(MainWindow).GetMethod("SignOut", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(SD.Main, null);
        await SignIn(SmokeData.CashierLogName, SmokeData.CashierPassword, "cashier");
        await Screen("light/cashier-cashier", () => { SD.Main!.OpenPage(SM.Find("cashier")!); return Task.CompletedTask; });
    }

    /// <summary>A tab of the product card that the plain page shot does not show.</summary>
    private static async Task ShowProductTab(int index)
    {
        SD.Main!.OpenPage(SM.Find("products")!);
        var page = SD.Main.CurrentPage as FrameworkElement ?? throw new InvalidOperationException("products page did not open");
        var tabs = page.FindName("ProductTabs") as TabControl ?? throw new InvalidOperationException("product tabs were not found");
        if (!await Until(() => page.IsLoaded, 10_000)) throw new InvalidOperationException("products page did not load");
        await Settle(800); // the page shows a new product (first tab) once its lists load
        tabs.SelectedIndex = index;
        if (!await Until(() => tabs.SelectedIndex == index, 5_000)) throw new InvalidOperationException("product tab did not open");
    }

    /// <summary>Opens a report menu on one report and waits for its rows (the seeded data fills each of them).</summary>
    private static async Task ShowReport(string menu, AlRaedSales.UI.Pages.Reports.ReportKind kind)
    {
        SD.Main!.OpenPage(SM.Find(menu)!);
        var page = SD.Main.CurrentPage as AlRaedSales.UI.Pages.Reports.PageReports
            ?? throw new InvalidOperationException($"{menu} did not open");
        await page.ShowReport(kind);
        var grid = page.FindName("ResultGrid") as DataGrid ?? throw new InvalidOperationException("result grid was not found");
        if (!await Until(() => grid.Items.Count > 0, 10_000)) throw new InvalidOperationException($"{kind} showed no rows");
    }

    /// <summary>The sales log switched to detailed: the switch alone shows the lines, with their product column.</summary>
    private static async Task ShowDetailedSales()
    {
        await ShowReport("sales-log", AlRaedSales.UI.Pages.Reports.ReportKind.Sales);
        var page = (AlRaedSales.UI.Pages.Reports.PageReports)SD.Main!.CurrentPage!;
        var grid = (DataGrid)page.FindName("ResultGrid");
        string[] Headers() => grid.Columns.Select(c => c.Header?.ToString() ?? "").ToArray();
        if (Headers().Contains(Lang.Col_Product)) throw new InvalidOperationException("the general list shows a product column");
        ((CheckBox)page.FindName("ChkDetailed")).IsChecked = true;
        if (!await Until(() => Headers().Contains(Lang.Col_Product), 10_000))
            throw new InvalidOperationException("the detailed switch did not show the lines");
    }

    /// <summary>The accounts report with a real statement of the seeded main cash box: header, counterparty and balances.</summary>
    private static async Task ShowMainBoxStatement(bool typeSummary)
    {
        SD.Main!.OpenPage(SM.Find("rep-accounts")!);
        var page = SD.Main.CurrentPage as AlRaedSales.UI.Pages.Reports.PageReports
            ?? throw new InvalidOperationException("accounts report did not open");
        var accounts = page.FindName("CmbAccount") as ComboBox ?? throw new InvalidOperationException("account selector was not found");
        if (!await Until(() => accounts.Items.Count > 1, 10_000)) throw new InvalidOperationException("accounts did not load");
        var main = (await SD.Get<AccountDataServices>().GetBySystemCode(SystemAccounts.MainCashBox))!.Id;
        accounts.SelectedValue = main;
        if (accounts.SelectedIndex != 1) throw new InvalidOperationException("the main cash box is not first in the account list");
        var all = page.FindName("BtnStatementAll") as Button ?? throw new InvalidOperationException("statement button was not found");
        all.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var header = page.FindName("StatementHeader") as FrameworkElement ?? throw new InvalidOperationException("statement header was not found");
        if (!await Until(() => header.IsVisible, 10_000)) throw new InvalidOperationException("the statement did not show");
        if (!typeSummary) return;
        // The summary switch must stay reachable while the summary shows, so it can be turned off again.
        var toggle = page.FindName("ChkTypeSummary") as CheckBox ?? throw new InvalidOperationException("summary switch was not found");
        toggle.IsChecked = true;
        await Settle(300);
        var summary = page.FindName("StatementSummaryGrid") as FrameworkElement ?? throw new InvalidOperationException("summary was not found");
        if (!summary.IsVisible || toggle.ActualHeight == 0 || !toggle.IsVisible) throw new InvalidOperationException("the summary hid its own switch");
        var top = toggle.TranslatePoint(new Point(0, 0), header).Y;
        if (top < 0 || top + toggle.ActualHeight > header.ActualHeight + 1) throw new InvalidOperationException("the summary switch is clipped");
    }

    private async Task ExerciseCustomerInput(SmokeData data)
    {
        SD.Main!.OpenPage(SM.Find("sale")!);
        var page = SD.Main.CurrentPage as PageDocument ?? throw new InvalidOperationException("sale page did not open");
        if (!await Until(() => page.IsReady, 15_000)) throw new InvalidOperationException("sale page did not finish loading");

        var picker = page.FindName("CustomerPicker") as AccountPicker
            ?? throw new InvalidOperationException("customer picker was not found");
        var phone = page.FindName("TxtCustomerPhone") as TextBox
            ?? throw new InvalidOperationException("customer phone field was not found");
        var accountBox = page.FindName("CmbAccount") as ComboBox
            ?? throw new InvalidOperationException("customer account selector was not found");
        var cashCustomer = accountBox.SelectedItem as Account;
        if (cashCustomer?.SystemCode != SystemAccounts.CashCustomer || !string.IsNullOrEmpty(phone.Text))
            throw new InvalidOperationException("new sale did not start with the cash customer and an empty phone");

        picker.FocusInput();
        picker.SetSearchText("Smoke guest");
        phone.Text = "07001112233";
        var paid = page.FindName("TxtPaid") as TextBox
            ?? throw new InvalidOperationException("paid field was not found");
        paid.Text = "4000";
        var cashBox = page.FindName("CmbCashBox") as ComboBox
            ?? throw new InvalidOperationException("cash box selector was not found");
        if (cashBox.SelectedValue is null && cashBox.Items.Count > 0) cashBox.SelectedIndex = 0;
        if (cashBox.SelectedValue is null) throw new InvalidOperationException("cash box was not selected");

        var product = (await SD.Get<ProductDataServices>().Get(data.TeaProduct))!;
        var lines = (ObservableCollection<LineVm>)typeof(PageDocument)
            .GetField("_lines", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
        lines.Add(new LineVm
        {
            ProductId = data.TeaProduct, ProductName = product.Name, Units = product.Units,
            UnitId = data.TeaUnit, Quantity = "1", Price = "4000", Discount = "0",
        });
        await (Task)typeof(PageDocument).GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(page, null)!;

        var guest = (await SD.Get<DocumentService>().List(DocumentType.Sale))
            .OrderByDescending(row => row.Id).FirstOrDefault();
        var savedGuest = guest is null ? null : await SD.Get<DocumentService>().Get(guest.Id);
        if (savedGuest?.CustomerName != "Smoke guest" || savedGuest.CustomerPhone != "07001112233"
            || savedGuest.AccountId != cashCustomer!.Id)
            throw new InvalidOperationException("manual customer details were not saved on the cash sale");
        if (accountBox.SelectedItem is not Account resetCustomer || resetCustomer.SystemCode != SystemAccounts.CashCustomer
            || picker.SearchText != resetCustomer.Name || phone.Text.Length != 0 || paid.Text is not ("" or "0") || lines.Count != 0)
            throw new InvalidOperationException($"saving did not reset: account={accountBox.SelectedValue}, search='{picker.SearchText}', "
                + $"phone='{phone.Text}', paid='{paid.Text}', lines={lines.Count}");

        picker.FocusInput();
        picker.SetSearchText("أحمد علي");
        var suggestions = picker.FindName("SuggestionsList") as ListBox
            ?? throw new InvalidOperationException("customer suggestions were not found");
        if (!await Until(() => suggestions.SelectedItem is Account, 5_000)
            || suggestions.SelectedItem is not Account selected || selected.Id != data.CustomerAccount)
            throw new InvalidOperationException("registered customer was not suggested");
        typeof(AccountPicker).GetMethod("Choose", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(picker, [selected]);
        if (!await Until(() => accountBox.SelectedValue is int id && id == data.CustomerAccount
            && phone.Text == "07701234567", 5_000))
            throw new InvalidOperationException("choosing a registered customer did not fill its phone");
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
        if (role == "admin") await ExerciseLogin(login, password);
        login.BtnLogin.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        At($"light/{role}-home");
        if (!await Until(() => SD.Main is { IsLoaded: true }, 30_000)) throw new InvalidOperationException($"{role}: main window did not open");
        SD.Main!.WindowState = WindowState.Normal;
        SD.Main.Width = 1440;
        SD.Main.Height = 900;
        await Settle(800);
        Shot(SD.Main, $"light/{role}-home");
    }

    /// <summary>
    /// The sign-in window's own controls: the password shown and hidden again (one value in both boxes), and the
    /// window in the dark theme. The theme is applied directly and never saved.
    /// </summary>
    private async Task ExerciseLogin(FrmLogin login, string password)
    {
        var show = (Button)login.FindName("BtnShowPassword");
        var shown = (TextBox)login.FindName("TxtPasswordShown");
        show.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle(300);
        if (shown.Visibility != Visibility.Visible || shown.Text != password || login.TxtPassword.Visibility == Visibility.Visible)
            throw new InvalidOperationException("login: showing the password did not show the typed value");
        Shot(login, "light/admin-login-password-shown");
        show.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle(200);
        if (login.TxtPassword.Visibility != Visibility.Visible || login.TxtPassword.Password != password)
            throw new InvalidOperationException("login: hiding the password lost the typed value");
        ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Dark); // never saved
        await Settle(500);
        Shot(login, "dark/admin-login");
        ThemeManager.Apply(PrimaryShades.DefaultHex, Utility.ThemeMode.Light);
        await Settle(300);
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

    /// <summary>Enum values that have a text in Lang different from their name: showing the bare name is a missing converter.</summary>
    private static readonly HashSet<string> EnumNames = typeof(Utility.Currency).Assembly.GetTypes()
        .Concat(typeof(AlRaedSales.UI.Pages.Reports.ReportKind).Assembly.GetTypes())
        .Concat(typeof(ReportService).Assembly.GetTypes())
        .Where(t => t.IsEnum && t.IsPublic)
        .SelectMany(t => Enum.GetNames(t).Where(n =>
            Lang.ResourceManager.GetString($"Enum_{t.Name}_{n}", Lang.Culture) is { } text && text != n))
        .ToHashSet();

    private void Shot(FrameworkElement element, string name)
    {
        // A shown text that is a .NET type name means an object was displayed without its display member.
        foreach (var text in Texts(element).Distinct())
            if (TypeName.IsMatch(text)) Fail("type-name", $"shown text is a type name: {text}");
            else if (EnumNames.Contains(text)) Fail("enum-name", $"shown text is an untranslated enum value: {text}");

        foreach (var clipped in ClippedButtons(element)) Fail("clipped", $"button is cut off: {clipped}");
        AuditDesign(element, name);

        var path = Path.Combine(outDir, name.Replace('/', Path.DirectorySeparatorChar) + ".png");
        if (Capture.Save(element, path)) _shots.Add(name);
        else Fail("blank", $"empty capture: {path}");
    }

    /// <summary>
    /// Visible buttons that their layout cuts off: a bar wider than its slot clips its last buttons, which then look
    /// like they are there but cannot be read or pressed whole. Content that scrolls is clipped on purpose and skipped.
    /// </summary>
    private static IEnumerable<string> ClippedButtons(FrameworkElement root)
    {
        foreach (var button in Descendants<System.Windows.Controls.Primitives.ButtonBase>(root))
        {
            if (!button.IsVisible || button.ActualWidth < 1 || button is System.Windows.Controls.Primitives.DataGridColumnHeader) continue;
            var box = new Rect(0, 0, button.ActualWidth, button.ActualHeight);
            for (DependencyObject? p = System.Windows.Media.VisualTreeHelper.GetParent(button); p is not null && p != root;
                 p = System.Windows.Media.VisualTreeHelper.GetParent(p))
            {
                if (p is ScrollContentPresenter or ScrollViewer or System.Windows.Controls.Primitives.TabPanel or DataGrid) break;
                if (p is not FrameworkElement fe) continue;
                var clip = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(fe)?.Bounds ?? (fe.ClipToBounds ? new Rect(fe.RenderSize) : Rect.Empty);
                if (clip.IsEmpty) continue;
                var inParent = button.TransformToAncestor(fe).TransformBounds(box);
                if (inParent.Left < clip.Left - 2 || inParent.Right > clip.Right + 2 || inParent.Top < clip.Top - 2 || inParent.Bottom > clip.Bottom + 2)
                {
                    yield return $"{button.Content ?? button.Name} in {fe.GetType().Name} {fe.Name}";
                    break;
                }
            }
        }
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
