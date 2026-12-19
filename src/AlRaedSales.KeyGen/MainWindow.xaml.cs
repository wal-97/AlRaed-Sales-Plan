using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.KeyGen;

/// <summary>
/// Makes the activation key of a customer's machine code with the private key, and keeps a list of every key made
/// (issued-keys.csv beside the private key). The private key is read from private-key.txt beside this program, or
/// from %LOCALAPPDATA%\AlRaedSales.KeyGen, or from the repository's keys folder; it must match the public key built into the program.
/// </summary>
public partial class MainWindow : Window
{
    private string? _privateKey;
    private string? _folder;

    public sealed record Issued(string Date, string Customer, string Machine, string Key);

    public MainWindow()
    {
        InitializeComponent();
        LoadPrivateKey();
        LoadIssued();
        Loaded += (_, _) => TxtMachine.Focus();
    }

    private static IEnumerable<string> KeyPlaces()
    {
        yield return AppContext.BaseDirectory;
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales.KeyGen");
        // Run from the repository (dotnet run): the copy kept in its keys folder.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "keys", "private-key.txt")))
            {
                yield return Path.Combine(dir.FullName, "keys");
                yield break;
            }
    }

    private void LoadPrivateKey()
    {
        foreach (var dir in KeyPlaces())
        {
            var file = Path.Combine(dir, "private-key.txt");
            if (!File.Exists(file)) continue;
            try
            {
                var key = File.ReadAllText(file).Trim();
                if (Licensing.PublicKeyOf(key) != Licensing.PublicKey)
                {
                    Fail(string.Format(Lang.KeyGen_KeyMismatch, file));
                    return;
                }
                _privateKey = key;
                _folder = dir;
                TxtKeyState.Text = string.Format(Lang.KeyGen_KeyFound, file);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException
                                           or System.Security.Cryptography.CryptographicException)
            {
                Fail(string.Format(Lang.KeyGen_KeyMismatch, file));
                return;
            }
        }
        Fail(string.Format(Lang.KeyGen_KeyMissing, string.Join(Environment.NewLine, KeyPlaces())));
    }

    private void Fail(string message)
    {
        TxtKeyState.Text = message;
        KeyState.Background = new SolidColorBrush(Color.FromRgb(0xFD, 0xEC, 0xEA));
        BtnGenerate.IsEnabled = false;
    }

    private string? LogFile => _folder is null ? null : Path.Combine(_folder, "issued-keys.csv");

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        TxtError.Text = "";
        if (_privateKey is null) return;
        var code = Licensing.Normalize(TxtMachine.Text);
        if (code.Length != 16)
        {
            TxtError.Text = Lang.KeyGen_BadCode;
            return;
        }
        var machine = string.Join('-', Enumerable.Range(0, 4).Select(i => code.Substring(i * 4, 4)));
        var key = Licensing.Sign(_privateKey, machine);
        // The same check the program makes, so a key handed out is known to work.
        if (!Licensing.Verify(machine, key))
        {
            TxtError.Text = Lang.KeyGen_SelfCheckFailed;
            return;
        }
        TxtMachine.Text = machine;
        TxtKey.Text = key;
        BtnCopy.IsEnabled = true;
        BtnCopy.Content = Lang.Btn_Copy;
        Append(new Issued(DateTime.Now.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture), TxtCustomer.Text.Trim(), machine, key));
        LoadIssued();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (TxtKey.Text.Length == 0) return;
        try { Clipboard.SetText(TxtKey.Text); }
        catch (System.Runtime.InteropServices.COMException) { return; }
        BtnCopy.Content = Lang.Msg_Copied;
    }

    private void Issued_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GridIssued.SelectedItem is not Issued row) return;
        TxtCustomer.Text = row.Customer;
        TxtMachine.Text = row.Machine;
        TxtKey.Text = row.Key;
        BtnCopy.IsEnabled = true;
        BtnCopy.Content = Lang.Btn_Copy;
    }

    // ---- issued-keys.csv: date, customer, machine code, key (UTF-8 with BOM, so Excel shows the Arabic names) ----

    private void Append(Issued row)
    {
        if (LogFile is not { } file) return;
        try
        {
            var line = string.Join(',', new[] { row.Date, row.Customer, row.Machine, row.Key }.Select(Quote)) + Environment.NewLine;
            if (!File.Exists(file)) File.WriteAllText(file, line, new UTF8Encoding(true));
            else File.AppendAllText(file, line, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TxtError.Text = string.Format(Lang.KeyGen_LogFailed, file);
        }
    }

    private void LoadIssued()
    {
        var rows = new List<Issued>();
        if (LogFile is { } file && File.Exists(file))
        {
            try
            {
                foreach (var line in File.ReadAllLines(file))
                    if (Split(line) is { Count: 4 } f) rows.Add(new Issued(f[0], f[1], f[2], f[3]));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        rows.Reverse(); // newest first
        GridIssued.ItemsSource = rows;
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    private static List<string> Split(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields;
    }
}
