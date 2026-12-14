using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.Posting;

public enum ProfitBy { Invoice = 1, Customer = 2, Product = 3, Warehouse = 4, Company = 5 }

public sealed record TrialRow(int AccountId, string Account, AccountKind Kind, Currency Currency, decimal Debit, decimal Credit, decimal Balance);
public sealed record DocReportRow(int DocumentId, DocumentType Type, long? Number, DateOnly Date, string? Account, Currency Currency,
    decimal Gross, decimal Discount, decimal Net, decimal Paid, bool IsReversal, string? Product = null, decimal Quantity = 0, decimal Price = 0);
public sealed record ProfitRow(string Key, decimal Sales, decimal Returns, decimal NetSales, decimal Cost, decimal Profit, decimal? MarginPercent);
public sealed record StatementRow(DateOnly Date, int DocumentId, DocumentType? Type, long? Number, string? Note, decimal Debit, decimal Credit, decimal Balance);
/// <summary>A statement line; Counterparty names the account on the other side of the movement (the cash box, the party, the target).</summary>
public sealed record StatementReportRow(DateOnly Date, int DocumentId, DocumentType? Type, long? Number, string? Counterparty, string? Note, string? Description,
    decimal DebitIqd, decimal CreditIqd, decimal BalanceIqd, decimal DebitUsd, decimal CreditUsd, decimal BalanceUsd);
public sealed record StockRow(int ProductId, string Product, string Warehouse, decimal Quantity, decimal? AverageCost, decimal? Value);
public sealed record MovementRow(DateOnly Date, int DocumentId, DocumentType Type, long? Number, string Warehouse, decimal In, decimal Out, decimal Balance, decimal? UnitCost);
public sealed record LosingRow(int DocumentId, long? Number, DateOnly Date, string? Account, string Product, decimal Quantity, decimal SalePrice, decimal UnitCost, decimal Difference);

/// <summary>
/// Reports (docs/01 §6): the period is by document date, "to" includes the whole day, drafts are excluded.
/// A reversed document stays on its date and its reversal appears negative on the reversal's date, so reports
/// agree with the books. Amounts in IQD use the rate stored on each document. Cost and profit need CostProfit.View.
/// </summary>
public sealed class ReportService(AppDbContextFactory factory, UserContext ctx)
{
    [Requires(Permissions.ReportsView)]
    public async Task<List<TrialRow>> TrialBalance()
    {
        ctx.Require(Permissions.ReportsView);
        using var db = factory.Create();
        var rows = await db.JournalLines.GroupBy(l => new { l.AccountId, l.Currency })
            .Select(g => new { g.Key.AccountId, g.Key.Currency, D = g.Sum(x => x.Debit), C = g.Sum(x => x.Credit) }).ToListAsync();
        var acc = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id);
        return rows.Select(r => new TrialRow(r.AccountId, acc[r.AccountId].Name, acc[r.AccountId].Kind, r.Currency, r.D, r.C, r.D - r.C))
            .OrderBy(r => r.Kind).ThenBy(r => r.Account).ToList();
    }

    /// <summary>Lists of a document type: one row per document (general) or per line (detailed); both total the same.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<DocReportRow>> Documents(DocumentType type, DateOnly from, DateOnly to, int? accountId = null, bool detailed = false)
    {
        ctx.Require(Permissions.ReportsView);
        using var db = factory.Create();
        var docs = await db.Documents.AsNoTracking().Include(d => d.Lines).ThenInclude(l => l.Product).Include(d => d.Account)
            .Where(d => d.Type == type && d.Status != DocumentStatus.Draft && d.Date >= from && d.Date <= to)
            .Where(d => accountId == null || d.AccountId == accountId)
            .OrderBy(d => d.Date).ThenBy(d => d.Number).ToListAsync();
        var originals = await OriginalsOf(db, docs);
        var rows = new List<DocReportRow>();
        foreach (var d in docs)
        {
            var source = d.ReversalOfId is null ? d : originals[d.ReversalOfId.Value];
            var sign = d.ReversalOfId is null ? 1 : -1;
            if (DocumentService.IsVoucher(type))
            {
                rows.Add(new DocReportRow(d.Id, d.Type, d.Number, d.Date, d.Account?.Name, d.Currency, sign * source.Amount, 0, sign * source.Amount, 0, sign < 0));
                continue;
            }
            if (!detailed)
            {
                var gross = source.Lines.Sum(l => l.Quantity * l.Price);
                var net = source.LinesNet;
                rows.Add(new DocReportRow(d.Id, d.Type, d.Number, d.Date, d.Account?.Name, d.Currency, sign * gross, sign * (gross - net), sign * net,
                    sign * source.Paid, sign < 0));
            }
            else
                rows.AddRange(source.Lines.Select(l => new DocReportRow(d.Id, d.Type, d.Number, d.Date, d.Account?.Name, d.Currency,
                    sign * l.Quantity * l.Price, sign * (l.Quantity * l.Price - l.NetAmount), sign * l.NetAmount, 0, sign < 0,
                    l.Product?.Name, sign * l.Quantity, l.Price)));
        }
        return rows;
    }

    private static async Task<Dictionary<int, Document>> OriginalsOf(AppDbContext db, List<Document> docs)
    {
        var ids = docs.Where(d => d.ReversalOfId is not null).Select(d => d.ReversalOfId!.Value).ToList();
        // With the product's company, so a reversal lands on the same company row as the document it reverses.
        return await db.Documents.AsNoTracking().Include(d => d.Lines).ThenInclude(l => l.Product).ThenInclude(p => p!.Company)
            .Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id);
    }

    /// <summary>Profit in IQD grouped by invoice, customer, product, warehouse or company: net sales after returns minus
    /// the cost fixed on the lines. A zero cost base makes the margin "not computable" (null).</summary>
    [Requires(Permissions.CostProfitView)]
    public async Task<List<ProfitRow>> Profit(ProfitBy by, DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.CostProfitView);
        ctx.Require(Permissions.ReportsView);
        var lines = await SaleLines(from, to);
        return lines.GroupBy(l => by switch
            {
                ProfitBy.Invoice => $"#{l.InvoiceNumber}",
                ProfitBy.Customer => l.Account ?? "",
                ProfitBy.Product => l.Product,
                ProfitBy.Warehouse => l.Warehouse,
                _ => l.Company ?? "",
            })
            .Select(g =>
            {
                var sales = g.Where(x => x.Revenue > 0).Sum(x => x.Revenue);
                var returns = -g.Where(x => x.Revenue < 0).Sum(x => x.Revenue);
                var cost = g.Sum(x => x.Cost);
                var net = sales - returns;
                return new ProfitRow(g.Key, sales, returns, net, cost, net - cost, cost == 0 ? null : Math.Round((net - cost) / cost * 100, 2));
            })
            .OrderByDescending(r => r.Profit).ToList();
    }

    [Requires(Permissions.CostProfitView)]
    public async Task<List<LosingRow>> LosingSales(DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.CostProfitView);
        var lines = await SaleLines(from, to);
        return lines.Where(l => l.IsOriginalSale && l.Quantity != 0 && l.Revenue < l.Cost)
            .Select(l => new LosingRow(l.DocumentId, l.InvoiceNumber, l.Date, l.Account, l.Product, l.Quantity,
                Math.Round(l.Revenue / l.Quantity, 4), Math.Round(l.Cost / l.Quantity, 4), l.Revenue - l.Cost))
            .ToList();
    }

    private sealed record SaleLine(int DocumentId, long? InvoiceNumber, DateOnly Date, string? Account, string Product, string? Company,
        string Warehouse, decimal Quantity, decimal Revenue, decimal Cost, bool IsOriginalSale);

    /// <summary>Sale and sale-return lines in IQD (returns and reversals negative), by document date.</summary>
    private async Task<List<SaleLine>> SaleLines(DateOnly from, DateOnly to)
    {
        using var db = factory.Create();
        var docs = await db.Documents.AsNoTracking()
            .Include(d => d.Lines).ThenInclude(l => l.Product).ThenInclude(p => p!.Company)
            .Include(d => d.Account).Include(d => d.Warehouse)
            .Where(d => (d.Type == DocumentType.Sale || d.Type == DocumentType.SaleReturn) && d.Status != DocumentStatus.Draft
                        && d.Date >= from && d.Date <= to)
            .ToListAsync();
        var originals = await OriginalsOf(db, docs);
        // A return (or its reversal) is grouped under the number of the sale it returns, not its own number.
        var saleIds = docs.Select(d => d.ReversalOfId is null ? d : originals[d.ReversalOfId.Value])
            .Where(s => s.Type == DocumentType.SaleReturn && s.SourceDocumentId is not null).Select(s => s.SourceDocumentId!.Value).Distinct().ToList();
        var saleNumbers = await db.Documents.Where(x => saleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Number);
        var result = new List<SaleLine>();
        foreach (var d in docs)
        {
            var src = d.ReversalOfId is null ? d : originals[d.ReversalOfId.Value];
            var sign = (d.Type == DocumentType.SaleReturn ? -1 : 1) * (d.ReversalOfId is null ? 1 : -1);
            var invoiceNumber = src.Type == DocumentType.SaleReturn && src.SourceDocumentId is not null
                ? saleNumbers.GetValueOrDefault(src.SourceDocumentId.Value) : src.Number;
            foreach (var l in src.Lines)
                result.Add(new SaleLine(d.Id, invoiceNumber, d.Date, d.Account?.Name, l.Product!.Name, l.Product.Company?.Name,
                    d.Warehouse?.Name ?? "", sign * l.BaseQuantity, sign * Math.Round(l.NetAmount * src.ExchangeRate, 4),
                    sign * Math.Round(l.UnitCost * l.BaseQuantity, 4), d.Type == DocumentType.Sale && d.ReversalOfId is null && d.Status != DocumentStatus.Reversed));
        }
        return result;
    }

    /// <summary>Account statement: opening balance before the period, then each movement with a running balance.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<StatementRow>> Statement(int accountId, Currency currency, DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.ReportsView);
        using var db = factory.Create();
        var lines = from l in db.JournalLines
                    join e in db.JournalEntries on l.EntryId equals e.Id
                    join d in db.Documents on e.DocumentId equals d.Id
                    where l.AccountId == accountId && l.Currency == currency
                    select new { e.Date, l.Debit, l.Credit, d.Id, d.Type, d.Number, d.ReversalOfId, LineId = l.Id };
        var opening = await lines.Where(x => x.Date < from).SumAsync(x => (decimal?)(x.Debit - x.Credit)) ?? 0;
        var rows = await lines.Where(x => x.Date >= from && x.Date <= to).OrderBy(x => x.Date).ThenBy(x => x.LineId).ToListAsync();
        var result = new List<StatementRow> { new(from, 0, null, null, "opening", 0, 0, opening) };
        var running = opening;
        foreach (var r in rows)
        {
            running += r.Debit - r.Credit;
            result.Add(new StatementRow(r.Date, r.Id, r.Type, r.Number, r.ReversalOfId is null ? null : "reversal", r.Debit, r.Credit, running));
        }
        return result;
    }

    /// <summary>Account statement with independent IQD and USD opening and running balances.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<StatementReportRow>> StatementBothCurrencies(int accountId, DateOnly? from, DateOnly? to)
    {
        ctx.Require(Permissions.ReportsView);
        if (from is not null && to is not null && from > to)
            throw new ArgumentOutOfRangeException(nameof(to), "The statement end date must not precede its start date.");
        using var db = factory.Create();
        var lines = from l in db.JournalLines
                    join e in db.JournalEntries on l.EntryId equals e.Id
                    join d in db.Documents on e.DocumentId equals d.Id
                    where l.AccountId == accountId
                    select new { e.Date, l.Currency, l.Debit, l.Credit, d.Id, d.Type, d.Number, d.ReversalOfId, d.Notes, LineId = l.Id,
                                 l.EntryId, d.AccountId, d.CashBoxId, d.TargetAccountId };

        var openingIqd = from is null ? 0 : await lines.Where(x => x.Date < from.Value && x.Currency == Currency.IQD)
            .SumAsync(x => (decimal?)(x.Debit - x.Credit)) ?? 0;
        var openingUsd = from is null ? 0 : await lines.Where(x => x.Date < from.Value && x.Currency == Currency.USD)
            .SumAsync(x => (decimal?)(x.Debit - x.Credit)) ?? 0;
        var movementQuery = lines;
        if (from is not null) movementQuery = movementQuery.Where(x => x.Date >= from.Value);
        if (to is not null) movementQuery = movementQuery.Where(x => x.Date <= to.Value);
        var movements = await movementQuery.OrderBy(x => x.Date).ThenBy(x => x.LineId).ToListAsync();

        var entryIds = movements.Select(m => m.EntryId).Distinct().ToList();
        var others = (await (from l in db.JournalLines
                             join a in db.Accounts on l.AccountId equals a.Id
                             where entryIds.Contains(l.EntryId) && l.AccountId != accountId
                             select new { l.EntryId, l.AccountId, l.Currency, l.Debit, l.Credit, a.Name, a.IsSystem, l.Id })
                .ToListAsync())
            .ToLookup(x => x.EntryId);

        // The other side of a line: a line of the same entry on the opposite side with the same currency and amount,
        // preferring the document's own accounts (party, cash box, target), then ordinary accounts, then system ones.
        string? Counterparty(int entryId, Currency currency, decimal debit, decimal credit, int? party, int? box, int? target)
        {
            var opposite = others[entryId].Where(o => o.Currency == currency && (debit > 0 ? o.Credit == debit : o.Debit == credit)).ToList();
            if (opposite.Count == 0) opposite = others[entryId].Where(o => o.Currency == currency && (debit > 0 ? o.Credit > 0 : o.Debit > 0)).ToList();
            return opposite
                .OrderBy(o => o.AccountId == party || o.AccountId == box || o.AccountId == target ? 0 : o.IsSystem ? 2 : 1)
                .ThenBy(o => o.Id)
                .FirstOrDefault()?.Name;
        }

        var balanceIqd = openingIqd;
        var balanceUsd = openingUsd;
        var result = new List<StatementReportRow>
        {
            new(from ?? movements.FirstOrDefault()?.Date ?? DateOnly.FromDateTime(DateTime.Today), 0, null, null, null, "opening", null,
                0, 0, openingIqd, 0, 0, openingUsd),
        };
        foreach (var movement in movements)
        {
            var debitIqd = movement.Currency == Currency.IQD ? movement.Debit : 0;
            var creditIqd = movement.Currency == Currency.IQD ? movement.Credit : 0;
            var debitUsd = movement.Currency == Currency.USD ? movement.Debit : 0;
            var creditUsd = movement.Currency == Currency.USD ? movement.Credit : 0;
            balanceIqd += debitIqd - creditIqd;
            balanceUsd += debitUsd - creditUsd;
            result.Add(new StatementReportRow(movement.Date, movement.Id, movement.Type, movement.Number,
                Counterparty(movement.EntryId, movement.Currency, movement.Debit, movement.Credit,
                    movement.AccountId, movement.CashBoxId, movement.TargetAccountId),
                movement.ReversalOfId is null ? null : "reversal", movement.Notes,
                debitIqd, creditIqd, balanceIqd, debitUsd, creditUsd, balanceUsd));
        }
        return result;
    }

    /// <summary>Stock on hand per product and warehouse; cost and value only with CostProfit.View.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<StockRow>> Stock(int? warehouseId = null, string? search = null)
    {
        ctx.Require(Permissions.ReportsView);
        var seeCost = ctx.Has(Permissions.CostProfitView);
        using var db = factory.Create();
        var q = from b in db.StockBalances
                join p in db.Products on b.ProductId equals p.Id
                join w in db.Warehouses on b.WarehouseId equals w.Id
                where (warehouseId == null || b.WarehouseId == warehouseId) && (search == null || p.Name.Contains(search))
                select new { b.ProductId, p.Name, Wh = w.Name, b.Quantity, b.Value };
        var rows = await q.OrderBy(x => x.Name).ThenBy(x => x.Wh).ToListAsync();
        return rows.Select(r => new StockRow(r.ProductId, r.Name, r.Wh, r.Quantity,
            seeCost ? (r.Quantity == 0 ? 0 : Math.Round(r.Value / r.Quantity, 4)) : null, seeCost ? r.Value : null)).ToList();
    }

    /// <summary>Movements of a product with the running quantity from the opening balance before the period.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<MovementRow>> ItemMovement(int productId, DateOnly from, DateOnly to, int? warehouseId = null)
    {
        ctx.Require(Permissions.ReportsView);
        var seeCost = ctx.Has(Permissions.CostProfitView);
        using var db = factory.Create();
        var q = from m in db.StockMovements
                join d in db.Documents on m.DocumentId equals d.Id
                join w in db.Warehouses on m.WarehouseId equals w.Id
                where m.ProductId == productId && (warehouseId == null || m.WarehouseId == warehouseId)
                select new { d.Date, d.Id, d.Type, d.Number, Wh = w.Name, m.BaseQuantity, m.UnitCost, MoveId = m.Id };
        var opening = await q.Where(x => x.Date < from).SumAsync(x => (decimal?)x.BaseQuantity) ?? 0;
        var rows = await q.Where(x => x.Date >= from && x.Date <= to).OrderBy(x => x.Date).ThenBy(x => x.MoveId).ToListAsync();
        var running = opening;
        var result = new List<MovementRow> { new(from, 0, DocumentType.OpeningStock, null, "", 0, 0, opening, null) };
        foreach (var r in rows)
        {
            running += r.BaseQuantity;
            result.Add(new MovementRow(r.Date, r.Id, r.Type, r.Number, r.Wh, Math.Max(r.BaseQuantity, 0), Math.Max(-r.BaseQuantity, 0), running,
                seeCost ? r.UnitCost : null));
        }
        return result;
    }

    [Requires(Permissions.UsersManage)]
    public async Task<List<AuditEntry>> Audit(DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.UsersManage);
        using var db = factory.Create();
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        return await db.AuditLog.AsNoTracking().Where(a => a.At >= start && a.At < end).OrderByDescending(a => a.Id).Take(2000).ToListAsync();
    }
}
