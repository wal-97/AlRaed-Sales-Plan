using System.IO;
using Microsoft.Win32;
using Utility;

namespace AlRaedSales.Utils;

/// <summary>
/// This machine's activation state: activated with a key made for its code, or in the trial (7 days). The trial start
/// is kept in three places (current user's registry, ProgramData, LocalAppData) and the installer's date in
/// HKLM; the earliest counts. The key is kept in ProgramData (all users) and LocalAppData.
/// </summary>
public static class LicenseGate
{
    private const string UserKey = @"Software\AlRaedSales";
    private static readonly string Shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlRaedSales");
    private static readonly string Local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales");

    private static string? _code;

    /// <summary>This machine's code, shown to the customer to send for a key.</summary>
    public static string MachineCode => _code ??= Licensing.MachineCode(MachineId());

    public static bool Activated { get; private set; }

    public static Licensing.TrialStatus? Trial { get; private set; }

    /// <summary>The program may run: activated, or the trial has days left.</summary>
    public static bool Usable => Activated || Trial is { Expired: false };

    /// <summary>Reads the key and, when there is none, the trial. Called once at startup (never in the smoke check).</summary>
    public static void Check()
    {
        Activated = SavedKeys().Any(k => Licensing.Verify(MachineCode, k));
        Trial = Activated ? null : Licensing.Evaluate(MachineCode, new Store(), DateTime.Now);
    }

    /// <summary>Checks and saves a key; false when it was not made for this machine.</summary>
    public static bool Activate(string key)
    {
        if (!Licensing.Verify(MachineCode, key)) return false;
        var normalized = key.Trim();
        var saved = false;
        foreach (var dir in new[] { Shared, Local })
            saved |= TryWrite(Path.Combine(dir, "license.key"), normalized);
        Activated = saved;
        if (saved) Trial = null;
        return saved;
    }

    private static IEnumerable<string> SavedKeys()
    {
        foreach (var dir in new[] { Shared, Local })
            if (TryRead(Path.Combine(dir, "license.key")) is { } k) yield return k;
    }

    /// <summary>Windows' own id of this installation (set when Windows is installed); falls back to the computer name.</summary>
    private static string MachineId()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string id && id.Length > 0) return id;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return Environment.MachineName;
    }

    private sealed class Store : Licensing.ITrialStore
    {
        public IReadOnlyList<string?> ReadStamps() =>
            [ReadUser(), TryRead(Path.Combine(Shared, "trial.dat")), TryRead(Path.Combine(Local, "trial.dat"))];

        public void WriteStamp(string stamp)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(UserKey);
                key.SetValue("Trial", stamp);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            TryWrite(Path.Combine(Shared, "trial.dat"), stamp);
            TryWrite(Path.Combine(Local, "trial.dat"), stamp);
        }

        /// <summary>Written by the installer on the first installation (yyyy-MM-dd), and kept when the program is removed.</summary>
        public DateTime? InstalledOn
        {
            get
            {
                try
                {
                    using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(UserKey);
                    return key?.GetValue("Installed") is string s && DateTime.TryParseExact(s, "yyyy-MM-dd",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
            }
        }

        private static string? ReadUser()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(UserKey);
                return key?.GetValue("Trial") as string;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
        }
    }

    private static string? TryRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool TryWrite(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
