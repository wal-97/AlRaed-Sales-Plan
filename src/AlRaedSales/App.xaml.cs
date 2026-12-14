using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using AlRaedSales.Controls;
using AlRaedSales.Themes;
using AlRaedSales.UI.Pages.General;
using AlRaedSales.Utils;
using Domain.Security;
using Microsoft.Win32;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales;

public partial class App : Application
{
    private bool _handlingError;

    protected override void OnStartup(StartupEventArgs e)
    {
        // The smoke check drives startup itself: no saved preferences, no FrmWait, no working database.
        if (Headless.Active) return;
        ConfigureUi(UiPreferences.Load());
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        DispatcherUnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += (_, args) => { ErrorLog.Write(args.Exception); args.SetObserved(); };

        base.OnStartup(e);
        new FrmWait().Show();
    }

    /// <summary>Culture, font, input commands and theme. Shared by startup and the screen smoke check (which passes defaults).</summary>
    internal void ConfigureUi(UiPreferences prefs)
    {
        AppCulture.Apply();
        // WPF formats bound values with the element Language. en-US gives Latin digits and '.' decimals,
        // which match AppCulture; dates and money use explicit formats.
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("en-US")));

        // Cairo everywhere, including elements outside any window's tree (popups, tooltips, adorners).
        var cairo = (FontFamily)Resources["Font.Cairo"];
        TextElement.FontFamilyProperty.OverrideMetadata(typeof(TextElement), new FrameworkPropertyMetadata(cairo));
        System.Windows.Controls.TextBlock.FontFamilyProperty.OverrideMetadata(typeof(System.Windows.Controls.TextBlock),
            new FrameworkPropertyMetadata(cairo));

        InputCommands.Register();
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.TabControl), System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
            new System.Windows.Controls.SelectionChangedEventHandler(BringSelectedTabIntoView));
        SD.Prefs = prefs;
        ThemeManager.ApplySaved(SD.Prefs);
    }

    /// <summary>A tab strip that overflows scrolls the newly selected tab fully into view, so its title is never cut off.</summary>
    private static void BringSelectedTabIntoView(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not System.Windows.Controls.TabControl tabs) return;
        if (tabs.ItemContainerGenerator.ContainerFromItem(tabs.SelectedItem) is System.Windows.Controls.TabItem tab)
            tab.Dispatcher.BeginInvoke(() => tab.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>"Follow the system" mode re-reads the Windows light/dark preference when it changes.</summary>
    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // Utility.ThemeMode is spelled out: inside Application, ThemeMode names WPF's own property.
        if (e.Category != UserPreferenceCategory.General || SD.Prefs.ThemeMode != Utility.ThemeMode.System) return;
        Dispatcher.BeginInvoke(() => ThemeManager.ApplySaved(SD.Prefs));
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        var ex = e.Exception is AggregateException { InnerException: not null } ag ? ag.InnerException! : e.Exception;
        if (ex is PermissionDeniedException)
        {
            SD.Notify(Lang.Err_PermissionDenied, NotifyKind.Error);
            return;
        }
        ErrorLog.Write(ex);
        // Re-entrancy guard: if showing the error itself fails (e.g. a broken template) log and exit
        // instead of looping through error dialogs.
        if (_handlingError) { Shutdown(1); return; }
        _handlingError = true;
        try { SD.Notify(string.Format(Lang.Err_Unexpected, ex.Message), NotifyKind.Error); }
        catch (Exception inner) { ErrorLog.Write(inner); Shutdown(1); }
        finally { _handlingError = false; }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        if (SD.Host is not null)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SD.Host.StopAsync(cts.Token);
            SD.Host.Dispose();
        }
        base.OnExit(e);
    }
}
