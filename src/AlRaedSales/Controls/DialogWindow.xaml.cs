using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Utility.Properties.Langs;

namespace AlRaedSales.Controls;

public enum DialogKind { Info, Success, Warning, Danger }

/// <summary>
/// The system's dialog (design system §8), replacing MessageBox: dimmed owner, centred card, icon by kind,
/// primary button first. In a danger confirmation Enter does not confirm and focus starts on Cancel.
/// </summary>
public partial class DialogWindow : Window
{
    private bool _result;

    private DialogWindow(string title, string message, DialogKind kind, string primary, string? secondary, bool dangerous)
    {
        InitializeComponent();
        TxtTitle.Text = title;
        TxtMessage.Text = message;
        BtnPrimary.Content = primary;
        BtnSecondary.Content = secondary;
        BtnSecondary.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;

        var (icon, color, subtle) = kind switch
        {
            DialogKind.Success => ("success", "Success", "Success.Subtle"),
            DialogKind.Warning => ("alert", "Warning", "Warning.Subtle"),
            DialogKind.Danger => ("error", "Danger", "Danger.Subtle"),
            _ => ("info", "Primary", "Primary.Subtle"),
        };
        KindIcon.Kind = icon;
        KindIcon.SetResourceReference(ForegroundProperty, color);
        IconCircle.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, subtle);
        BtnPrimary.SetResourceReference(StyleProperty, dangerous ? "Btn.DangerSolid" : "Btn.Primary");

        if (dangerous)
        {
            BtnPrimary.IsDefault = false; // Enter must not delete
            Loaded += (_, _) => BtnSecondary.Focus();
        }
        else
        {
            BtnPrimary.IsDefault = true;
            Loaded += (_, _) => BtnPrimary.Focus();
        }
        Loaded += (_, _) => Animate();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private void Animate()
    {
        var d = new Duration(TimeSpan.FromMilliseconds(140));
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, d));
        Scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(1, d));
        Scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(1, d));
    }

    private void Primary_Click(object sender, RoutedEventArgs e) { _result = true; Close(); }
    private void Secondary_Click(object sender, RoutedEventArgs e) { _result = false; Close(); }

    /// <summary>Shows the dialog over the active window (or centred on screen when there is none).</summary>
    public static bool Show(string title, string message, DialogKind kind, string primary, string? secondary = null, bool dangerous = false)
    {
        if (Utils.Headless.Active)
        {
            if (Utils.Headless.AnswerNextDialog is { } answer)
            {
                Utils.Headless.AnswerNextDialog = null;
                Utils.Headless.AnsweredDialog = $"{title}: {message}";
                return answer;
            }
            Utils.Headless.Report!("dialog", $"{title}: {message}");
            return false;
        }
        var dlg = new DialogWindow(title, message, kind, primary, secondary, dangerous);
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w is not DialogWindow)
                    ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w is not DialogWindow);
        if (owner is not null)
        {
            dlg.Owner = owner;
            var bounds = ScreenBounds(owner);
            dlg.Left = bounds.Left; dlg.Top = bounds.Top; dlg.Width = bounds.Width; dlg.Height = bounds.Height;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.Width = 520; dlg.Height = 360;
        }
        dlg.ShowDialog();
        return dlg._result;
    }

    /// <summary>The owner's area on whichever monitor it is on, in device-independent units (works when maximised too).</summary>
    private static Rect ScreenBounds(Window owner)
    {
        var source = PresentationSource.FromVisual(owner);
        if (source?.CompositionTarget is null) return new Rect(owner.Left, owner.Top, owner.ActualWidth, owner.ActualHeight);
        var topLeft = source.CompositionTarget.TransformFromDevice.Transform(owner.PointToScreen(new Point(0, 0)));
        return new Rect(topLeft.X, topLeft.Y, owner.ActualWidth, owner.ActualHeight);
    }

    /// <summary>Asks for a line of text (e.g. a reversal reason); null when cancelled or left empty.</summary>
    public static string? Prompt(string title, string message, string? initial = null, bool ltr = false)
    {
        if (Utils.Headless.Active)
        {
            if (Utils.Headless.AnswerNextPrompt is { } answer)
            {
                Utils.Headless.AnswerNextPrompt = null;
                Utils.Headless.AnsweredDialog = $"{title}: {message}";
                return answer;
            }
            Utils.Headless.Report!("dialog", $"{title}: {message}");
            return null;
        }
        string? text = null;
        var dlg = new DialogWindow(title, message, DialogKind.Warning, Lang.Btn_Ok, Lang.Btn_Cancel, dangerous: false);
        dlg.TxtInput.Visibility = Visibility.Visible;
        dlg.TxtInput.Text = initial ?? "";
        if (ltr) dlg.TxtInput.FlowDirection = FlowDirection.LeftToRight;
        dlg.Loaded += (_, _) => { dlg.TxtInput.Focus(); dlg.TxtInput.SelectAll(); };
        dlg.BtnPrimary.Click += (_, _) => text = dlg.TxtInput.Text.Trim();
        ShowOver(dlg);
        return dlg._result && !string.IsNullOrWhiteSpace(text) ? text : null;
    }

    private static void ShowOver(DialogWindow dlg)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w is not DialogWindow)
                    ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w is not DialogWindow);
        if (owner is not null)
        {
            dlg.Owner = owner;
            var bounds = ScreenBounds(owner);
            dlg.Left = bounds.Left; dlg.Top = bounds.Top; dlg.Width = bounds.Width; dlg.Height = bounds.Height;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.Width = 520; dlg.Height = 400;
        }
        dlg.ShowDialog();
    }

    public static void Alert(string message, DialogKind kind = DialogKind.Info) => Show(Lang.AppTitle, message, kind, Lang.Btn_Ok);

    public static bool ConfirmDanger(string message) => Show(Lang.Dlg_ConfirmTitle, message, DialogKind.Danger, Lang.Btn_ConfirmDelete, Lang.Btn_Cancel, dangerous: true);

    public static bool Confirm(string message) => Show(Lang.Dlg_ConfirmTitle, message, DialogKind.Warning, Lang.Yes, Lang.Btn_Cancel);

    /// <summary>A question with its own two answers (both safe): true for the first.</summary>
    public static bool Ask(string message, string yes, string no) => Show(Lang.Dlg_ConfirmTitle, message, DialogKind.Info, yes, no);
}
