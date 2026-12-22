using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.Posting;

/// <summary>A cash box's sales on the day, and its actual balance (cash on hand) at the end of that day.</summary>
public sealed record CashBoxSalesTotalRow(int CashBoxId, string CashBoxName, decimal TotalIqd, decimal TotalUsd,
    decimal BalanceIqd = 0, decimal BalanceUsd = 0);
public sealed record CashBoxSalesDetailRow(string ProductName, decimal Quantity, Currency Currency, decimal SalePrice,
    decimal Total, string WarehouseName);

public sealed class CashBoxSalesDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Requires(Permissions.ReportsView)]
    public async Task<List<CashBoxSalesTotalRow>> TotalsByCashBox(DateOnly date)
    {
        ctx.Require(Permissions.ReportsView);
        using var db = factory.Create();
        // The employees' boxes only: the main cash box is not listed.
        var boxes = await db.Accounts.AsNoTracking()
            .Where(a => a.Kind == AccountKind.CashBox && a.SystemCode != SystemAccounts.MainCashBox)
            .OrderBy(a => a.Name).Select(a => new { a.Id, a.Name }).ToListAsync();
        var documents = await SalesOn(db, date).ToListAsync();
        var totals = documents.GroupBy(d => d.CashBoxId!.Value)
            .ToDictionary(g => g.Key, g => new CashBoxSalesAmounts(
                g.Where(d => d.Currency == Currency.IQD).Sum(d => SignedAmount(d, d.LinesNet)),
                g.Where(d => d.Currency == Currency.USD).Sum(d => SignedAmount(d, d.LinesNet))));

        var boxIds = boxes.Select(b => b.Id).ToList();
        var balances = (await (from l in db.JournalLines
                               join e in db.JournalEntries on l.EntryId equals e.Id
                               where boxIds.Contains(l.AccountId) && e.Date <= date
                               group l by new { l.AccountId, l.Currency } into g
                               select new { g.Key.AccountId, g.Key.Currency, Balance = g.Sum(x => x.Debit - x.Credit) })
                .ToListAsync())
            .ToDictionary(x => (x.AccountId, x.Currency), x => x.Balance);

        return boxes.Select(box =>
        {
            var amount = totals.GetValueOrDefault(box.Id);
            return new CashBoxSalesTotalRow(box.Id, box.Name, amount?.Iqd ?? 0, amount?.Usd ?? 0,
                balances.GetValueOrDefault((box.Id, Currency.IQD)), balances.GetValueOrDefault((box.Id, Currency.USD)));
        }).ToList();
    }

    [Requires(Permissions.ReportsView)]
    public async Task<List<CashBoxSalesDetailRow>> SalesDetails(int cashBoxId, DateOnly date)
    {
        ctx.Require(Permissions.ReportsView);
        using var db = factory.Create();
        var documents = await SalesOn(db, date, cashBoxId)
            .Include(d => d.Lines).ThenInclude(l => l.Product)
            .Include(d => d.Warehouse)
            .ToListAsync();

        return documents.SelectMany(d => d.Lines.OrderBy(l => l.Id).Select(line =>
            new CashBoxSalesDetailRow(line.Product!.Name, SignedAmount(d, line.Quantity), d.Currency,
                line.Price, SignedAmount(d, line.NetAmount), d.Warehouse?.Name ?? ""))).ToList();
    }

    private static IQueryable<Document> SalesOn(AppDbContext db, DateOnly date, int? cashBoxId = null) =>
        db.Documents.AsNoTracking()
            .Include(d => d.Lines)
            .Where(d => d.Date == date && d.Status != DocumentStatus.Draft && d.CashBoxId != null
                        && (cashBoxId == null || d.CashBoxId == cashBoxId)
                        && (d.Type == DocumentType.Sale || d.Type == DocumentType.SaleReturn))
            .OrderBy(d => d.Number).ThenBy(d => d.Id);

    private static decimal SignedAmount(Document document, decimal amount) =>
        amount * (document.Type == DocumentType.SaleReturn ? -1 : 1)
        * (document.ReversalOfId is null ? 1 : -1);

    private sealed record CashBoxSalesAmounts(decimal Iqd, decimal Usd);
}
