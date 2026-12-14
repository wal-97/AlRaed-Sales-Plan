using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace EntityDB.ServicesFolder;

internal static class SqlErrors
{
    public const int ForeignKey = 547;
    public const int Deadlock = 1205;

    /// <summary>EF may wrap the SqlException more than once (e.g. InvalidOperationException → DbUpdateException → SqlException).</summary>
    private static int? Number(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is SqlException sql) return sql.Number;
        return null;
    }

    public static bool IsForeignKey(DbUpdateException ex) => Number(ex) == ForeignKey;
    public static bool IsUnique(Exception ex) => Number(ex) is 2601 or 2627;
    public static bool IsUniqueIndex(Exception ex, string indexName)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is SqlException sql && sql.Message.Contains(indexName, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public static bool IsDeadlock(Exception ex) => Number(ex) == Deadlock;

    public static bool IsInUse(DbUpdateException ex) => IsForeignKey(ex);

    /// <summary>String or binary data would be truncated (value longer than its column).</summary>
    public static bool IsTruncation(Exception ex) => Number(ex) is 2628 or 8152;
}
