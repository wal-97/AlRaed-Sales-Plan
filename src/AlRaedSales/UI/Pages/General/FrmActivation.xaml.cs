using System.Windows;
using AlRaedSales.Controls;
using AlRaedSales.Utils;
using Utility.Properties.Langs;

namespace AlRaedSales.UI.Pages.General;

/// <summary>
/// Activation: shows this machine's code to send to the seller and takes the key made for it. At startup (trial over,
/// or chosen from the trial notice) it leads to the startup screen once activated; from the settings it just closes.
/// </summary>
public partial class FrmActivation : AppWindow
{
    private readonly bool _atStartup;
    private bool _continuing;

    public FrmActivation(bool atStartup)
    {
        InitializeComponent();
        _atStartup = atStartup;
        TxtMachineCode.Text = LicenseGate.MachineCode;
        ShowState();
        Loaded += (_, _) => TxtKey.Focus();
    }

    private void ShowState()
    {
        var trial = LicenseGate.Trial;
        TxtState.Text = LicenseGate.Activated ? Lang.Activation_Done
            : trial is null || trial.Expired ? (trial?.Tampered == true ? Lang.Trial_Tampered : Lang.Trial_Expired)
            : string.Format(Lang.Trial_DaysLeft, trial.DaysLeft);
        // Continue only while the trial runs; from the settings there is nothing to continue to.
        BtnContinue.Visibility = _atStartup && LicenseGate.Usable ? Visibility.Visible : Visibility.Collapsed;
        BtnExit.Content = _atStartup ? Lang.Btn_Exit : Lang.Btn_Close;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(TxtMachineCode.Text); }
        catch (System.Runtime.InteropServices.COMException) { return; } // the clipboard is held by another program
        TxtError.Text = "";
        BtnCopy.Content = Lang.Msg_Copied;
    }

    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtKey.Text)) { TxtError.Text = Lang.Err_ActivationKeyRequired; return; }
        if (!LicenseGate.Activate(TxtKey.Text)) { TxtError.Text = Lang.Err_ActivationKeyInvalid; return; }
        DialogWindow.Alert(Lang.Activation_Done, DialogKind.Success);
        Next();
    }

    private void Continue_Click(object sender, RoutedEventArgs e) => Next();

    private void Next()
    {
        _continuing = true;
        if (_atStartup) new FrmWait().Show();
        Close();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        if (_atStartup) Application.Current.Shutdown();
        else Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_atStartup && !_continuing && Application.Current.Windows.Count == 0) Application.Current.Shutdown();
    }
}
