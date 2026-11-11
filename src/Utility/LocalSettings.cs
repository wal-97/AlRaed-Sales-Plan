using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace Utility;

/// <summary>
/// Per-machine connection settings stored outside the repository in %LOCALAPPDATA%\AlRaedSales.
/// Windows integrated security only; no credentials are stored anywhere.
/// </summary>
public sealed class LocalSettings
{
    public string Server { get; set; } = ".";
    public string Database { get; set; } = "AlRaedSales";

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales", "settings.json");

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
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // fall back to defaults; the startup screen lets the user fix the values
        }
        return new LocalSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public string ConnectionString => Build(Server, Database);

    public static string Build(string server, string database) => new SqlConnectionStringBuilder
    {
        DataSource = server,
        InitialCatalog = database,
        IntegratedSecurity = true,
        TrustServerCertificate = true,
        MultipleActiveResultSets = false,
        ConnectTimeout = 8,
    }.ConnectionString;
}
