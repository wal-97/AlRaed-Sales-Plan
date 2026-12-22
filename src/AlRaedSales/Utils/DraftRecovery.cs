using System.IO;
using System.Text.Json;
using Utility;

namespace AlRaedSales.Utils;

/// <summary>One line of a document as it stood on the screen: the typed text, unchecked.</summary>
public sealed record RecoveredLine(int ProductId, int UnitId, string Quantity, string Price, string Discount, bool DiscountPercent,
    int? SourceLineId, string? BatchNo, DateTime? Expiry, bool ToDamaged);

/// <summary>
/// A document screen with changes not yet saved, as it stood: what is offered back when the program was closed without
/// saving it (power cut, crash, killed). Kept on this machine only, never in the database.
/// </summary>
public sealed record RecoveredDocument(string MenuKey, DocumentType Type, int? DocumentId, DateTime SavedAt, DateTime? Date,
    int? AccountId, string? Customer, string? Phone, string? Address, int? WarehouseId, int? TargetWarehouseId, int? SourceDocumentId,
    Currency? Currency, PriceLevel? PriceLevel, int? CashBoxId, string? Notes, string? Discount, bool DiscountPercent, string? Paid,
    List<RecoveredLine> Lines);

/// <summary>
/// The unsaved documents of this user on this database, one file a screen. Written a moment after each change, removed
/// once the document is saved, posted, emptied or deliberately discarded; what is left at the next sign-in is offered back.
/// </summary>
public static class DraftRecovery
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>The smoke check keeps its copies apart per run, so a run never meets the files of another.</summary>
    private static readonly string SmokeRun = Guid.NewGuid().ToString("N");

    /// <summary>The database this run works on (it changes only with a restart).</summary>
    private static readonly Lazy<string> Database = new(() => LocalSettings.Load().Database);

    /// <summary>The folder of the signed-in user on the current database (the smoke check writes under the temp folder).</summary>
    private static string Folder()
    {
        var database = Database.Value;
        var root = Headless.Active
            ? Path.Combine(Path.GetTempPath(), "AlRaedSales.UiSmoke", "recovery", SmokeRun)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales", "recovery");
        foreach (var c in Path.GetInvalidFileNameChars()) database = database.Replace(c, '_');
        return Path.Combine(root, database, SD.User.UserId.ToString());
    }

    private static string FileOf(Guid screen) => Path.Combine(Folder(), $"{screen:N}.json");

    public static void Save(Guid screen, RecoveredDocument document)
    {
        try
        {
            Directory.CreateDirectory(Folder());
            var path = FileOf(screen);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(document, Json));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy that cannot be written only means nothing to offer back later; the screen goes on.
        }
    }

    public static void Remove(Guid screen)
    {
        try { File.Delete(FileOf(screen)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What was left unsaved, oldest first; unreadable files are dropped.</summary>
    public static List<(string File, RecoveredDocument Document)> Pending()
    {
        var folder = Folder();
        if (!Directory.Exists(folder)) return [];
        var list = new List<(string, RecoveredDocument)>();
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<RecoveredDocument>(File.ReadAllText(file), Json) is { } d) list.Add((file, d));
                else File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return list.OrderBy(x => x.Item2.SavedAt).ToList();
    }

    public static void Forget(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
