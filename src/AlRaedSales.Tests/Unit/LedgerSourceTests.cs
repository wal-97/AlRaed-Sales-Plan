using System.Text.RegularExpressions;

namespace AlRaedSales.Tests.Unit;

/// <summary>docs/02 principle 1: one writer per balance; the immutable records are never removed or edited.</summary>
public class LedgerSourceTests
{
    private static string EntityDbDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var c = Path.Combine(d.FullName, "src", "EntityDB");
            if (Directory.Exists(c)) return c;
            if (Directory.Exists(Path.Combine(d.FullName, "EntityDB", "ServicesFolder"))) return Path.Combine(d.FullName, "EntityDB");
        }
        throw new DirectoryNotFoundException("EntityDB");
    }

    private static IEnumerable<(string Name, string Text)> ServiceSources() =>
        Directory.EnumerateFiles(Path.Combine(EntityDbDir(), "ServicesFolder"), "*.cs", SearchOption.AllDirectories)
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    [Fact]
    public void Balances_and_movements_are_written_only_by_the_two_ledgers()
    {
        var write = new Regex(@"\b(StockBalances|BatchBalances|StockMovements|AccountBalances|JournalEntries|JournalLines)\s*\.\s*(Add|AddRange|Remove|RemoveRange|Update|Attach)\b");
        var offenders = ServiceSources().Where(s => s.Name != "Ledgers.cs" && write.IsMatch(s.Text)).Select(s => s.Name).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Movements_entries_and_audit_are_never_removed_or_updated()
    {
        var remove = new Regex(@"\b(StockMovements|JournalEntries|JournalLines|AuditLog)\s*\.\s*(Remove|RemoveRange|Update|ExecuteDelete|ExecuteUpdate)\b");
        Assert.Empty(ServiceSources().Where(s => remove.IsMatch(s.Text)).Select(s => s.Name));
    }
}
