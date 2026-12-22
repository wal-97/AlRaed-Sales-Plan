using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AlRaedSales.Controls;
using AlRaedSales.Themes;
using AlRaedSales.UI.Pages.General;
using AlRaedSales.Utils;
using Domain.Security;
using EntityDB.ServicesFolder;
using EntityDB.ServicesFolder.MasterFolder;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales;

/// <summary>
/// Shell (design system §1): main menu on the right, top bar, tabs of open screens, toasts and quick search.
/// Rebuilds the menu whenever the session's permissions change, and closes tabs that lost their permission.
/// </summary>
public partial class MainWindow : AppWindow
{
    private bool _signingOut;
    private bool _navApplied;

    public MainWindow()
    {
        InitializeComponent();
        SD.Main = this;
        Nav.ItemInvoked += OpenPage;
        Nav.CompactToggled += compact => { SD.Prefs.NavCollapsed = compact; SD.SavePrefs(); Nav.SetCompact(compact); };
        SD.User.Changed += OnSessionChanged;
        ThemeManager.Changed += UpdateThemeButton;
        CommandBindings.Add(new CommandBinding(TabCommands.Close, (_, e) => { if (e.Parameter is TabItem t) TryClose(t); }));
        InputBindings.Add(new KeyBinding(new RelayCommand(CloseCurrentTab), Key.W, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(NextTab), Key.Tab, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(OpenSearch), Key.K, ModifierKeys.Control));
        KeyDown += OnKeyDown;
        SizeChanged += (_, _) => ApplyNavMode();
        Loaded += (_, _) =>
        {
            RefreshSession();
            ApplyNavMode();
            UpdateThemeButton();
            OpenPage(SM.Home);
            RefreshRate();
            RefreshStore();
            _ = AutoBackup.RunIfDue();
            _ = OfferRecovery();
        };
    }

    // ── unsaved documents left by the last run ─────────────────────

    /// <summary>The open document screens were left on purpose (signing out, closing the program): their copies go.</summary>
    private void DiscardRecoveries()
    {
        foreach (var page in Tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<UI.Pages.Documents.PageDocument>())
            page.DiscardRecovery();
    }

    /// <summary>
    /// Documents not saved when the program last stopped (power cut, crash) are offered back after signing in: each
    /// opens in its screen, unsaved, as it was typed. One a screen: the latest; turned down, they are dropped.
    /// </summary>
    public async Task OfferRecovery()
    {
        var pending = DraftRecovery.Pending();
        if (pending.Count == 0) return;
        var latest = pending.GroupBy(p => p.Document.MenuKey).Select(g => g.Last()).ToList();
        var restore = DialogWindow.Ask(string.Format(Lang.Recovery_Ask, latest.Count), Lang.Recovery_Restore, Lang.Recovery_Drop);
        var restored = 0;
        if (restore)
        {
            foreach (var (_, document) in latest)
            {
                var item = SM.Find(document.MenuKey);
                if (item is null || (item.Permission is not null && !SD.User.Has(item.Permission))) continue;
                OpenPage(item);
                if (CurrentPage is UI.Pages.Documents.PageDocument page && await page.Restore(document)) restored++;
            }
        }
        foreach (var (file, _) in pending) DraftRecovery.Forget(file); // a restored screen keeps its own copy again
        if (restore) SD.Notify(string.Format(Lang.Recovery_Done, restored, latest.Count), restored == latest.Count ? NotifyKind.Success : NotifyKind.Info);
    }

    // ── session & menu ─────────────────────────────────────────────

    private void OnSessionChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_signingOut) return;
        if (SD.User.IsSignedIn) { RefreshSession(); return; }
        // The session was ended without a sign-out request (e.g. this user was deactivated): back to sign-in.
        _signingOut = true;
        SD.Main = null;
        new FrmLogin().Show();
        Close();
    });

    private void RefreshSession()
    {
        TxtInitial.Text = SD.User.UserName.Length > 0 ? SD.User.UserName[..1] : "";
        BtnUser.ToolTip = UserCaption();
        // The rate chip opens the rates screen only for who may manage it; it stays readable (tooltip) for everyone.
        var canRates = SM.Find("rates") is { } rates && (rates.Permission is null || SD.User.Has(rates.Permission));
        Ui.SetIsActive(BtnRate, canRates);
        BtnRate.Cursor = canRates ? Cursors.Hand : Cursors.Arrow;
        Nav.Build(SM.Visible(SD.User.Has));

        // Tabs whose screen is no longer permitted are closed (edits cannot be kept without the permission).
        foreach (var t in Tabs.Items.OfType<TabItem>().ToList())
            if (t.Tag is NavItem { Permission: { } p } && !SD.User.Has(p)) Tabs.Items.Remove(t);
        if (Tabs.SelectedItem is TabItem { Tag: NavItem current }) Nav.SetActive(current.Key);
    }

    /// <summary>Collapses the menu below 1280 px unless the user pinned a state.</summary>
    private void ApplyNavMode()
    {
        if (!IsLoaded) return;
        var compact = SD.Prefs.NavCollapsed ?? ActualWidth < 1280;
        if (compact == Nav.IsCompact && _navApplied) return;
        _navApplied = true;
        Nav.SetCompact(compact);
    }

    // ── tabs ───────────────────────────────────────────────────────

    /// <summary>Opens a screen in a tab, or focuses its tab if already open.</summary>
    public void OpenPage(NavItem item)
    {
        if (item.Create is null || item.Permission is not null && !SD.User.Has(item.Permission)) return;
        foreach (TabItem t in Tabs.Items)
            if (t.Tag is NavItem n && n.Key == item.Key) { Tabs.SelectedItem = t; return; }

        var tab = new TabItem { Tag = item, Header = item.Title, Content = item.Create() };
        Ui.SetClosable(tab, item.Key != SM.Home.Key);
        tab.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) TryClose(tab); };
        Tabs.Items.Add(tab);
        Tabs.SelectedItem = tab;
    }

    /// <summary>The page in the selected tab.</summary>
    public UserControl? CurrentPage => (Tabs.SelectedItem as TabItem)?.Content as UserControl;

    public void SetTabTitle(UserControl page, string title)
    {
        var tab = Tabs.Items.OfType<TabItem>().FirstOrDefault(t => ReferenceEquals(t.Content, page));
        if (tab is null) return;
        tab.Header = title;
        if (Tabs.SelectedItem == tab)
        {
            TxtScreen.Text = title;
            if (tab.Tag is NavItem item)
            {
                var section = SM.Sections().FirstOrDefault(s => s.Key == item.SectionKey);
                TxtPath.Text = section is null || section.IsLeaf
                    ? Lang.Nav_Home
                    : $"{Lang.Nav_Home}  /  {section.Title}  /  {title}";
            }
        }
    }

    /// <summary>Opens the document's screen and loads the document into it.</summary>
    public async Task OpenDocument(Utility.DocumentType type, int id)
    {
        var item = SM.Find(SM.KeyFor(type));
        if (item is null || (item.Permission is not null && !SD.User.Has(item.Permission))) return;
        OpenPage(item);
        switch (CurrentPage)
        {
            case UI.Pages.Documents.PageDocument d: await d.Load(id); break;
            case UI.Pages.Documents.PageVoucher v: await v.Load(id); break;
        }
    }

    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs || Tabs.SelectedItem is not TabItem { Tag: NavItem item }) return;
        var section = SM.Sections().FirstOrDefault(s => s.Key == item.SectionKey);
        var title = (Tabs.SelectedItem as TabItem)?.Header?.ToString() ?? item.Title;
        TxtScreen.Text = title;
        TxtPath.Text = section is null || section.IsLeaf ? Lang.Nav_Home : $"{Lang.Nav_Home}  /  {section.Title}  /  {title}";
        Nav.SetActive(item.Key);
        RefreshRate(); // covers the day turning over while the program stays open
        if (Tabs.SelectedItem is TabItem { Content: PageHome home }) await home.Refresh();
    }

    /// <summary>Closes a tab; a screen with unsaved edits asks first (all close paths come here).</summary>
    private void TryClose(TabItem tab)
    {
        if (!Ui.GetClosable(tab)) return;
        if (tab.Content is IDirtyAware { IsDirty: true } && !DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        (tab.Content as UI.Pages.Documents.PageDocument)?.DiscardRecovery();
        Tabs.Items.Remove(tab);
    }

    /// <summary>The smoke check closes a tab the way the user does (the unsaved question included).</summary>
    internal void TabCloseForSmoke(TabItem tab) => TryClose(tab);

    private void CloseCurrentTab()
    {
        if (Tabs.SelectedItem is TabItem t) TryClose(t);
    }

    private void NextTab()
    {
        if (Tabs.Items.Count > 1) Tabs.SelectedIndex = (Tabs.SelectedIndex + 1) % Tabs.Items.Count;
    }

    /// <summary>Esc closes the current tab, unless a control used it first (grid edit, open drop-down, popup).</summary>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.Handled || SearchPopup.IsOpen) return;
        if (Keyboard.FocusedElement is TextBox box && FindAncestor<DataGrid>(box) is not null) return; // leaving a grid cell edit
        CloseCurrentTab();
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        for (DependencyObject? x = d; x is not null; x = VisualTreeHelper.GetParent(x) ?? LogicalTreeHelper.GetParent(x))
            if (x is T t) return t;
        return null;
    }

    // ── top bar ────────────────────────────────────────────────────

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        // Utility.ThemeMode is spelled out: inside Window, ThemeMode names WPF's own property.
        SD.Prefs.ThemeMode = ThemeManager.IsDark ? Utility.ThemeMode.Light : Utility.ThemeMode.Dark;
        ThemeManager.ApplySaved(SD.Prefs);
        SD.SavePrefs();
    }

    private void UpdateThemeButton() => Ui.SetIcon(BtnTheme, ThemeManager.IsDark ? "sun" : "moon");

    private void Help_Click(object sender, RoutedEventArgs e) =>
        DialogWindow.Show(Lang.Top_Help, Lang.Help_Shortcuts, DialogKind.Info, Lang.Btn_Ok);

    private int _rateRequest;

    /// <summary>
    /// Shows the dollar rate in effect today on the chip, or hides it when there is none. Called on load, on every tab
    /// switch and after the rates screen saves or deletes. A failed read is logged and hides the chip (no error toast on
    /// each tab switch); a reply that arrives after a newer request is dropped.
    /// </summary>
    public async void RefreshRate()
    {
        var request = ++_rateRequest;
        decimal? rate;
        try { rate = await SD.Get<ExchangeRateDataServices>().RateOn(DateOnly.FromDateTime(DateTime.Today)); }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            rate = null;
        }
        if (request != _rateRequest) return;
        BtnRate.Content = rate is { } r ? string.Format(Lang.Top_Rate, AppCulture.FormatQuantity(r)) : "";
        BtnRate.Visibility = rate is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Reads the shop printed on every printout (after sign-in and after the settings save it).</summary>
    public async void RefreshStore()
    {
        try { Printing.Store = await SD.Get<StoreProfileDataServices>().Get(); }
        catch (Exception ex) { ErrorLog.Write(ex); }
    }

    private void Rate_Click(object sender, RoutedEventArgs e)
    {
        if (SM.Find("rates") is { } rates) OpenPage(rates); // OpenPage itself refuses a screen without permission
    }

    /// <summary>The user's name, and the role under it unless the user is named after the role.</summary>
    private static string UserCaption()
    {
        var role = SM.RoleName(SD.User.RoleCode);
        return role.Length == 0 || role == SD.User.UserName.Trim() ? SD.User.UserName : $"{SD.User.UserName}\n{role}";
    }

    private void User_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = BtnUser, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = UserCaption(), IsEnabled = false });
        var pwd = new MenuItem { Header = Lang.User_ChangePassword };
        Ui.SetIcon(pwd, "lock");
        pwd.Click += (_, _) => new UI.Pages.Admin.ChangePasswordWindow { Owner = this }.ShowDialog();
        menu.Items.Add(pwd);
        menu.Items.Add(new Separator());
        var signOut = new MenuItem { Header = Lang.Btn_SignOut };
        Ui.SetIcon(signOut, "logout");
        signOut.Click += (_, _) => SignOut();
        menu.Items.Add(signOut);
        menu.IsOpen = true;
    }

    private void SignOut()
    {
        var dirty = Tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Content is IDirtyAware { IsDirty: true });
        if (dirty is not null)
        {
            Tabs.SelectedItem = dirty;
            if (!DialogWindow.Confirm(Lang.Ask_DiscardChanges)) return;
        }
        DiscardRecoveries();
        _signingOut = true;
        SD.User.SignOut();
        SD.Main = null;
        new FrmLogin().Show();
        Close();
    }

    // ── quick search ───────────────────────────────────────────────

    private void Search_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch()
    {
        TxtQuick.Text = "";
        FillQuick("");
        SearchPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => TxtQuick.Focus(), DispatcherPriority.Input);
    }

    /// <summary>Only permitted screens that are already built are offered.</summary>
    private void FillQuick(string text)
    {
        var items = SM.Visible(SD.User.Has).SelectMany(s => s.Items.Select(i => (Item: i, Section: s)))
            .Where(x => x.Item.IsReady && (text.Length == 0 || x.Item.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
            .Select(x => new ListBoxItem { Content = x.Section.IsLeaf ? x.Item.Title : $"{x.Item.Title}   ·   {x.Section.Title}", Tag = x.Item })
            .ToList();
        LstQuick.ItemsSource = items;
        LstQuick.SelectedIndex = items.Count > 0 ? 0 : -1;
    }

    private void Quick_TextChanged(object sender, TextChangedEventArgs e) => FillQuick(TxtQuick.Text.Trim());

    private void Quick_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && LstQuick.Items.Count > 0) { LstQuick.SelectedIndex = Math.Min(LstQuick.SelectedIndex + 1, LstQuick.Items.Count - 1); e.Handled = true; }
        else if (e.Key == Key.Up && LstQuick.Items.Count > 0) { LstQuick.SelectedIndex = Math.Max(LstQuick.SelectedIndex - 1, 0); e.Handled = true; }
        else if (e.Key == Key.Enter) { PickQuick(); e.Handled = true; }
        else if (e.Key == Key.Escape) { SearchPopup.IsOpen = false; e.Handled = true; }
    }

    private void Quick_MouseUp(object sender, MouseButtonEventArgs e) => PickQuick();

    private void PickQuick()
    {
        if (LstQuick.SelectedItem is not ListBoxItem { Tag: NavItem item }) return;
        SearchPopup.IsOpen = false;
        OpenPage(item);
    }

    // ── toasts ─────────────────────────────────────────────────────

    /// <summary>Toast (design system §8): Surface card, 4 px state strip on the start edge, state icon, up to 3.</summary>
    public void ShowToast(string message, NotifyKind kind)
    {
        var (icon, color) = kind switch
        {
            NotifyKind.Error => ("error", "Danger"),
            NotifyKind.Success => ("success", "Success"),
            _ => ("info", "Info"),
        };
        var strip = new Border { Width = 4, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2) };
        strip.SetResourceReference(Border.BackgroundProperty, color);
        var ic = new Icon { Kind = icon, Size = 20, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        ic.SetResourceReference(Control.ForegroundProperty, color);
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");
        var row = new DockPanel { Margin = new Thickness(16, 12, 14, 12) };
        DockPanel.SetDock(ic, Dock.Left);
        row.Children.Add(ic);
        row.Children.Add(text);
        var toast = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0), Opacity = 0,
            Child = new Grid { Children = { row, strip } }, Cursor = Cursors.Hand,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 48, ShadowDepth = 16, Direction = 270, Opacity = 0.24 },
        };
        toast.SetResourceReference(Border.BackgroundProperty, "Surface");
        toast.SetResourceReference(Border.BorderBrushProperty, "Border");
        toast.MouseUp += (_, _) => ToastHost.Children.Remove(toast);

        while (ToastHost.Children.Count >= 3) ToastHost.Children.RemoveAt(0);
        ToastHost.Children.Add(toast);
        toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == NotifyKind.Error ? 6 : 3) };
        timer.Tick += (_, _) => { timer.Stop(); ToastHost.Children.Remove(toast); };
        timer.Start();
    }

    private bool _closeChecked;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_signingOut && !_closeChecked && Tabs.Items.OfType<TabItem>().Any(t => t.Content is IDirtyAware { IsDirty: true })
            && !DialogWindow.Confirm(Lang.Ask_DiscardChanges))
            e.Cancel = true;
        if (!e.Cancel) DiscardRecoveries();
        // Closing the program (not signing out) first looks at when the data was last backed up.
        if (!e.Cancel && !_signingOut && !_closeChecked && !Headless.Active && SD.User.Has(Permissions.SettingsManage))
        {
            e.Cancel = true;
            _ = RemindBackupThenClose();
        }
        base.OnClosing(e);
    }

    /// <summary>Days without a backup after which closing the program offers one.</summary>
    private const int BackupReminderDays = 7;

    /// <summary>
    /// When the last backup (by hand or on schedule, from any machine) is a week old or there is none, closing offers to
    /// take one first. Turned down, it is not asked again that day. Unknown (the server's history unreadable), nothing is asked.
    /// </summary>
    private async Task RemindBackupThenClose()
    {
        try
        {
            var settings = LocalSettings.Load();
            var svc = SD.Get<BackupService>();
            if (settings.BackupReminderDeclined?.Date != DateTime.Today && await svc.LastBackupAt() is { IsOk: true } last
                && (last.Value is null || (DateTime.Now - last.Value.Value).TotalDays >= BackupReminderDays))
            {
                var question = last.Value is { } at
                    ? string.Format(Lang.Ask_BackupBeforeClose, (int)(DateTime.Now - at).TotalDays)
                    : Lang.Ask_BackupNeverBeforeClose;
                if (DialogWindow.Show(Lang.Dlg_BackupTitle, question, DialogKind.Warning, Lang.Btn_BackupNow, Lang.Btn_CloseWithoutBackup))
                {
                    SD.Notify(Lang.Msg_BackupRunning, NotifyKind.Info);
                    IsEnabled = false;
                    var r = await svc.Backup();
                    IsEnabled = true;
                    // A failed backup keeps the program open, so the user knows and can try again.
                    if (!SD.Report(r)) return;
                    DialogWindow.Alert(string.Format(Lang.Msg_BackupDone, r.Value), DialogKind.Success);
                }
                else LocalSettings.Update(x => x.BackupReminderDeclined = DateTime.Today);
            }
        }
        catch (Exception ex)
        {
            // The reminder never keeps the program from closing.
            ErrorLog.Write(ex);
        }
        _closeChecked = true;
        // The program may have been ended meanwhile (the window is then already closed).
        if (PresentationSource.FromVisual(this) is not null) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        SD.User.Changed -= OnSessionChanged;
        ThemeManager.Changed -= UpdateThemeButton;
        base.OnClosed(e);
        if (!_signingOut) Application.Current.Shutdown();
    }
}

public sealed class RelayCommand(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
