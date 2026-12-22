using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace Utility;

/// <summary>
/// Per-machine connection settings stored outside the repository in %LOCALAPPDATA%\AlRaedSales.
/// Windows integrated security only; no credentials are stored anywhere.
/// </summary>
public sealed class LocalSettings
{
    /// <summary>SQL Server or LocalDB; <see cref="Server"/> is kept while LocalDB is chosen, so switching back restores it.</summary>
    public DbConnectionMode Mode { get; set; } = DbConnectionMode.SqlServer;

    public string Server { get; set; } = ".";

    /// <summary>The automatic LocalDB instance that SqlLocalDB.msi installs; it starts by itself on the first connection.</summary>
    public const string LocalDbServer = @"(localdb)\MSSQLLocalDB";

    /// <summary>The server actually connected to: the LocalDB instance in LocalDB mode, otherwise <see cref="Server"/>.</summary>
    [JsonIgnore]
    public string EffectiveServer => Mode == DbConnectionMode.LocalDb ? LocalDbServer : Server;
    public string Database { get; set; } = "AlRaedSales";

    /// <summary>Days between automatic backups taken at sign-in on this machine; 0 turns them off.</summary>
    public int AutoBackupDays { get; set; }

    /// <summary>
    /// The folder of the automatic copies (on the database server's computer, which writes them; for LocalDB or a server
    /// on this computer, a folder here, such as a second drive or a flash drive). Empty: the server's backup folder.
    /// </summary>
    public string? AutoBackupFolder { get; set; }

    /// <summary>How many automatic copies are kept in that folder; the older ones are removed.</summary>
    public int AutoBackupKeep { get; set; } = 7;

    /// <summary>When this machine last took an automatic backup.</summary>
    public DateTime? LastAutoBackup { get; set; }
    /// <summary>The day the backup reminder at closing was last turned down: it is not asked again that day.</summary>
    public DateTime? BackupReminderDeclined { get; set; }

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales", "settings.json");

    /// <summary>Installed with the program (deploy/defaults.json): the first-run connection of a new machine.</summary>
    private static string DefaultsPath => Path.Combine(AppContext.BaseDirectory, "defaults.json");

    public static LocalSettings Load()
    {
        var s = Read();
        // Development/demo override: run against another database without touching the saved settings.
        var db = Environment.GetEnvironmentVariable("ALRAED_DATABASE");
        if (!string.IsNullOrWhiteSpace(db)) s.Database = db.Trim();
        return s;
    }

    private static LocalSettings Read()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<LocalSettings>(File.ReadAllText(FilePath)) ?? new LocalSettings();
            // Nothing saved on this machine yet: the defaults the installer put beside the program (LocalDB), if any.
            if (File.Exists(DefaultsPath))
                return JsonSerializer.Deserialize<LocalSettings>(File.ReadAllText(DefaultsPath)) ?? new LocalSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // fall back to defaults; the startup screen lets the user fix the values
        }
        return new LocalSettings();
    }

    /// <summary>Changes the saved file as stored (a database override from the environment is never written back).</summary>
    public static void Update(Action<LocalSettings> change)
    {
        var s = Read();
        change(s);
        s.Save();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    [JsonIgnore]
    public string ConnectionString => Build(EffectiveServer, Database);

    public static bool IsLocalDb(string server) => server.TrimStart().StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase);

    public static string Build(string server, string database) => new SqlConnectionStringBuilder
    {
        DataSource = server,
        InitialCatalog = database,
        IntegratedSecurity = true,
        TrustServerCertificate = true,
        MultipleActiveResultSets = false,
        // LocalDB starts its instance on the first connection, which can take far longer than a running server.
        ConnectTimeout = IsLocalDb(server) ? 60 : 8,
    }.ConnectionString;
}
