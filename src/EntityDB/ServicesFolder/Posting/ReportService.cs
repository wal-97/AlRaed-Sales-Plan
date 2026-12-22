using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.Posting;

public enum ProfitBy { Invoice = 1, Customer = 2, Product = 3, Warehouse = 4, Company = 5 }
public enum SalesBy { Day = 1, Month = 2, User = 3, Customer = 4, Product = 5 }
/// <summary>The period a profit-and-costs report adds up by.</summary>
public enum PeriodBy { Month = 1, Year = 2 }

/// <summary>
/// A month or a year in IQD: net sales after returns, the cost of what was sold, the gross profit, the expenses booked to
/// expense accounts (dollars at their documents' rate), and the net profit. The margin is net profit over net sales (null without sales).
/// </summary>
public sealed record PeriodProfitRow(string Key, decimal NetSales, decimal Cost, decimal GrossProfit, decimal Expenses, decimal NetProfit, decimal? MarginPercent);

/// <summary>
/// A product's statement over a period: its quantity before, in, out and after (base unit), its average cost and stock value
/// now, what it sold in the period and the profit on it (costs only for those who may see them), and its movements.
/// </summary>
public sealed record ProductStatementData(string Product, string? Unit, decimal Opening, decimal In, decimal Out, decimal Closing,
    decimal? AverageCost, decimal? StockValue, decimal SoldQuantity, decimal NetSales, decimal? Cost, decimal? Profit, List<MovementRow> Rows);

/// <summary>Sales of a period grouped by day, month, user, customer or product, in IQD: sales, returns and their net.
/// Quantity is in base units and means something only by product. Invoices counts the sales (not returns) in the group.</summary>
public sealed record SalesRow(string Key, int Invoices, decimal Quantity, decimal Sales, decimal Returns, decimal Net);
/// <summary>A product ranked by the net base quantity it sold in the period (returns subtract).</summary>
public sealed record BestSellerRow(int Rank, string Product, decimal Quantity, decimal Net, int Invoices);
/// <summary>A product with stock in the sellable warehouses and no sale since a date. Value needs CostProfit.View.
/// Days counts from its last sale, or from when it first came in if it never sold.</summary>
public sealed record StagnantRow(int ProductId, string Product, decimal Quantity, decimal? Value, DateOnly? LastSale, int? Days);
/// <summary>The home figures: today's and the month's net sales (IQD) and invoices, the month's profit (null without
/// CostProfit.View), cash in the cash boxes, what customers owe us and what we owe suppliers, by currency.</summary>
public sealed record DashboardData(decimal SalesToday, int InvoicesToday, decimal SalesMonth, int InvoicesMonth, decimal? ProfitMonth,
    decimal CashIqd, decimal CashUsd, decimal CustomersIqd, decimal CustomersUsd, decimal SuppliersIqd, decimal SuppliersUsd);

/// <summary>One account's debt split by age (days since the movements that make it up); OldestDays is the age of the oldest part.</summary>
public sealed record AgingRow(int AccountId, string Account, AccountKind Kind, string? Phone, Currency Currency, decimal Balance,
    decimal Days0To30, decimal Days31To60, decimal Days61To90, decimal Over90, int? OldestDays);

public sealed record TrialRow(int AccountId, string Account, AccountKind Kind, Currency Currency, decimal Debit, decimal Credit, decimal Balance);
public sealed record DocReportRow(int DocumentId, DocumentType Type, long? Number, DateOnly Date, string? Account, Currency Currency,
    decimal Gross, decimal Discount, decimal Net, decimal Paid, bool IsReversal, string? Product = null, decimal Quantity = 0, decimal Price = 0);
public sealed record ProfitRow(string Key, decimal Sales, decimal Returns, decimal NetSales, decimal Cost, decimal Profit, decimal? MarginPercent);
public sealed record StatementRow(DateOnly Date, int DocumentId, DocumentType? Type, long? Number, string? Note, decimal Debit, decimal Credit, decimal Balance);
/// <summary>A statement line; Counterparty names the account on the other side of the movement (the cash box, the party, the target).</summary>
public sealed record StatementReportRow(DateOnly Date, int DocumentId, DocumentType? Type, long? Number, string? Counterparty, string? Note, string? Description,
    decimal DebitIqd, decimal CreditIqd, decimal BalanceIqd, decimal DebitUsd, decimal CreditUsd, decimal BalanceUsd);
public sealed record StockRow(int ProductId, string Product, string Warehouse, decimal Quantity, decimal? AverageCost, decimal? Value);
/// <summary>A product on a count sheet: its base unit and what the books hold in the warehouse (zero when nothing).</summary>
public sealed record CountSheetRow(int ProductId, string Product, string? Group, int UnitId, string Unit, decimal Quantity, bool TrackBatches);
public sealed record MovementRow(DateOnly Date, int DocumentId, DocumentType Type, long? Number, string Warehouse, string? Party, decimal In, decimal Out, decimal Balance, decimal? UnitCost);
/// <summary>
/// A stock alert. Current and Limit are in the alert's own measure: base quantity for the stock limits, days for stagnation
/// (days since the last sale against the alert days), the month's net sold quantity against the target, and for expiry
/// the quantity concerned against the alert days. Expiry rows also carry the batch and its date.
/// </summary>
public sealed record StockAlertRow(int ProductId, string Product, StockAlertKind Alert, decimal Current, decimal Limit,
    string? BatchNo, DateOnly? ExpiryDate);
/// <summary>A cash box over a period in one currency: what it held before, what came in and went out, and what it holds at the end.</summary>
public sealed record CashBoxDayRow(int CashBoxId, string CashBox, Currency Currency, decimal Opening, decimal In, decimal Out, decimal Closing);
/// <summary>An audit entry for display: who did it, on which document, and the values it changed.
/// Product is the line's product for a price change; Before and After hold the old and new price, the reversing
/// document's number for a reversal, or the plan ("count x financed amount") for a new installment plan.</summary>
public sealed record AuditRow(DateTime At, string User, AuditAction Action, AuditEntity? Entity, string? Record, DocumentType? Type, long? Number,
    string? Product, string? Reason, string? Before, string? After, int? DocumentId);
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

    /// <summary>
    /// Debt aging: what each customer owes (and what is owed to each supplier), split by how old the debt is. Payments
    /// settle the oldest debts first, so the balance is made of the newest movements that raised it: they are taken from
    /// the newest back until the balance is covered, each in the bucket of its age on <paramref name="asOf"/>. A movement
    /// that was reversed, and its reversal, are left out.
    /// </summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<AgingRow>> DebtAging(DateOnly asOf)
    {
        ctx.Require(Permissions.ReportsView);
        using var db = factory.Create();
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.Kind == AccountKind.Customer || a.Kind == AccountKind.Supplier).ToDictionaryAsync(a => a.Id);
        var balances = (await db.AccountBalances.AsNoTracking().ToListAsync())
            .Where(b => accounts.TryGetValue(b.AccountId, out var a) && (a.Kind == AccountKind.Customer ? b.Balance > 0 : b.Balance < 0))
            .ToList();
        var ids = balances.Select(b => b.AccountId).Distinct().ToList();
        var reversed = await db.JournalEntries.Where(e => e.ReversalOfId != null).Select(e => e.ReversalOfId!.Value).ToListAsync();
        var movements = await (from l in db.JournalLines
                               join e in db.JournalEntries on l.EntryId equals e.Id
                               where ids.Contains(l.AccountId) && e.ReversalOfId == null && !reversed.Contains(e.Id)
                               select new { l.AccountId, l.Currency, e.Date, l.Debit, l.Credit }).ToListAsync();
        var rows = new List<AgingRow>();
        foreach (var b in balances)
        {
            var account = accounts[b.AccountId];
            var customer = account.Kind == AccountKind.Customer;
            var left = Math.Abs(b.Balance);
            var buckets = new decimal[4];
            DateOnly? oldest = null;
            foreach (var m in movements.Where(m => m.AccountId == b.AccountId && m.Currency == b.Currency)
                         .OrderByDescending(m => m.Date))
            {
                if (left <= 0) break;
                var raised = customer ? m.Debit : m.Credit;
                if (raised <= 0) continue;
                var part = Math.Min(raised, left);
                left -= part;
                buckets[Bucket(asOf.DayNumber - m.Date.DayNumber)] += part;
                oldest = m.Date;
            }
            buckets[3] += left; // more than the movements found (none recorded): counted as the oldest
            rows.Add(new AgingRow(account.Id, account.Name, account.Kind, account.Phone, b.Currency, Math.Abs(b.Balance),
                buckets[0], buckets[1], buckets[2], buckets[3], oldest is null ? null : asOf.DayNumber - oldest.Value.DayNumber));
        }
        return rows.OrderBy(r => r.Kind).ThenByDescending(r => r.Over90).ThenByDescending(r => r.Balance).ToList();

        static int Bucket(int days) => days <= 30 ? 0 : days <= 60 ? 1 : days <= 90 ? 2 : 3;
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
            // A sale to a walk-in customer is on the cash customer account: the list shows the name typed on it.
            var party = source.CustomerName ?? d.Account?.Name;
            if (type == DocumentType.AccountTransfer)
            {
                // A transfer carries dinars and dollars together: one row per currency it moved.
                if (source.Amount != 0)
                    rows.Add(new DocReportRow(d.Id, d.Type, d.Number, d.Date, party, Currency.IQD, sign * source.Amount, 0, sign * source.Amount, 0, sign < 0));
                if (source.UsdAmount != 0)
                    rows.Add(new DocReportRow(d.Id, d.Type, d.Number, d.Date, party, Currency.USD, sign * source.UsdAmount, 0, sign * source.UsdAmount, 0, sign < 0));
                continue;
            }
            if (DocumentService.IsVoucher(type))
            {
                rows.Add(new DocReportRow(d.Id, d.Type, d.Number, d.Date, party, d.Currency, sign * source.Amount, 0, sign * source.Amount, 0, sign < 0));
                continue;
            }
            if (!detailed)
            {
                var gross = source.Lines.Sum(l => l.Quantity * l.Price);
                var net = source.LinesNet;
                rows.Add(new DocReportRow(d.Id, d.Type, d.Number, d.Date, party, d.Currency, sign * gross, sign * (gross - net), sign * net,
                    sign * source.Paid, sign < 0));
            }
            else
                rows.AddRange(source.Lines.Select(l => new DocReportRow(d.Id, d.Type, d.Number, d.Date, party, d.Currency,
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

    /// <summary>Sales grouped by day, month, the user who posted the document, customer or product (no costs: any report viewer).</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<SalesRow>> Sales(SalesBy by, DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.ReportsView);
        var lines = await SaleLines(from, to);
        Dictionary<int, string> users = [];
        if (by == SalesBy.User)
        {
            using var db = factory.Create();
            users = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Name);
        }
        var rows = lines.GroupBy(l => by switch
            {
                SalesBy.Day => l.Date.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture),
                SalesBy.Month => l.Date.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture),
                SalesBy.User => l.UserId is { } u ? users.GetValueOrDefault(u, "") : "",
                SalesBy.Customer => l.Account ?? "",
                _ => l.Product,
            })
            .Select(g =>
            {
                var sales = g.Where(x => x.Revenue > 0).Sum(x => x.Revenue);
                var returns = -g.Where(x => x.Revenue < 0).Sum(x => x.Revenue);
                return new SalesRow(g.Key, g.Where(x => x.IsOriginalSale).Select(x => x.DocumentId).Distinct().Count(),
                    g.Sum(x => x.Quantity), sales, returns, sales - returns);
            });
        return (by is SalesBy.Day or SalesBy.Month ? rows.OrderBy(r => r.Key) : rows.OrderByDescending(r => r.Net)).ToList();
    }

    /// <summary>The products that sold the most in the period, by net base quantity, best first.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<BestSellerRow>> BestSellers(DateOnly from, DateOnly to, int top = 50)
    {
        ctx.Require(Permissions.ReportsView);
        var lines = await SaleLines(from, to);
        return lines.GroupBy(l => l.Product)
            .Select(g => (Product: g.Key, Quantity: g.Sum(x => x.Quantity), Net: g.Sum(x => x.Revenue),
                Invoices: g.Where(x => x.IsOriginalSale).Select(x => x.DocumentId).Distinct().Count()))
            .Where(x => x.Quantity > 0)
            .OrderByDescending(x => x.Quantity).ThenByDescending(x => x.Net).Take(top)
            .Select((x, i) => new BestSellerRow(i + 1, x.Product, x.Quantity, x.Net, x.Invoices))
            .ToList();
    }

    /// <summary>
    /// Stagnant stock for every product, not only those with a stagnation alert on their card: products with stock in the
    /// sellable warehouses and no posted sale on or after <paramref name="since"/>, the longest idle first.
    /// </summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<StagnantRow>> Stagnant(DateOnly since, DateOnly? today = null)
    {
        ctx.Require(Permissions.ReportsView);
        var day = today ?? DateOnly.FromDateTime(DateTime.Today);
        var showValue = ctx.Has(Permissions.CostProfitView);
        using var db = factory.Create();
        var onHand = await (from b in db.StockBalances
                            join w in db.Warehouses on b.WarehouseId equals w.Id
                            join p in db.Products on b.ProductId equals p.Id
                            where w.Kind == WarehouseKind.Sellable && p.IsActive && p.Kind != ProductKind.Service
                            group b by new { b.ProductId, p.Name } into g
                            select new { g.Key.ProductId, g.Key.Name, Quantity = g.Sum(x => x.Quantity), Value = g.Sum(x => x.Value) })
            .Where(x => x.Quantity > 0).ToListAsync();
        if (onHand.Count == 0) return [];
        var ids = onHand.Select(x => x.ProductId).ToList();
        var lastSale = await (from m in db.StockMovements
                              join d in db.Documents on m.DocumentId equals d.Id
                              where ids.Contains(m.ProductId) && d.Type == DocumentType.Sale && d.Status == DocumentStatus.Posted && d.ReversalOfId == null
                              group d by m.ProductId into g
                              select new { g.Key, Date = g.Max(x => x.Date) })
            .ToDictionaryAsync(x => x.Key, x => x.Date);
        var firstIn = await (from m in db.StockMovements
                             join d in db.Documents on m.DocumentId equals d.Id
                             where ids.Contains(m.ProductId) && m.BaseQuantity > 0
                             group d by m.ProductId into g
                             select new { g.Key, Date = g.Min(x => x.Date) })
            .ToDictionaryAsync(x => x.Key, x => x.Date);
        return onHand
            .Where(x => !lastSale.TryGetValue(x.ProductId, out var sold) || sold < since)
            .Select(x =>
            {
                DateOnly? last = lastSale.TryGetValue(x.ProductId, out var s) ? s : null;
                DateOnly? from = last ?? (firstIn.TryGetValue(x.ProductId, out var f) ? f : null);
                return new StagnantRow(x.ProductId, x.Name, x.Quantity, showValue ? x.Value : null, last,
                    from is null ? null : day.DayNumber - from.Value.DayNumber);
            })
            .OrderByDescending(r => r.Days ?? int.MaxValue).ThenBy(r => r.Product).ToList();
    }

    /// <summary>The home figures for <paramref name="today"/> and its month; profit only for users who may see costs.</summary>
    [Requires(Permissions.ReportsView)]
    public async Task<DashboardData> Dashboard(DateOnly? today = null)
    {
        ctx.Require(Permissions.ReportsView);
        var day = today ?? DateOnly.FromDateTime(DateTime.Today);
        var lines = await SaleLines(new DateOnly(day.Year, day.Month, 1), day);
        var todayLines = lines.Where(l => l.Date == day).ToList();
        static int Invoices(IEnumerable<SaleLine> x) => x.Where(l => l.IsOriginalSale).Select(l => l.DocumentId).Distinct().Count();
        using var db = factory.Create();
        var balances = await (from b in db.AccountBalances
                              join a in db.Accounts on b.AccountId equals a.Id
                              where a.Kind == AccountKind.CashBox || a.Kind == AccountKind.Customer || a.Kind == AccountKind.Supplier
                              select new { a.Kind, b.Currency, b.Balance }).ToListAsync();
        decimal Sum(AccountKind kind, Currency c, int sign) =>
            balances.Where(b => b.Kind == kind && b.Currency == c && sign * b.Balance > 0).Sum(b => sign * b.Balance);
        return new DashboardData(
            todayLines.Sum(l => l.Revenue), Invoices(todayLines), lines.Sum(l => l.Revenue), Invoices(lines),
            ctx.Has(Permissions.CostProfitView) ? lines.Sum(l => l.Revenue - l.Cost) : null,
            balances.Where(b => b.Kind == AccountKind.CashBox && b.Currency == Currency.IQD).Sum(b => b.Balance),
            balances.Where(b => b.Kind == AccountKind.CashBox && b.Currency == Currency.USD).Sum(b => b.Balance),
            Sum(AccountKind.Customer, Currency.IQD, 1), Sum(AccountKind.Customer, Currency.USD, 1),
            Sum(AccountKind.Supplier, Currency.IQD, -1), Sum(AccountKind.Supplier, Currency.USD, -1));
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
        string Warehouse, decimal Quantity, decimal Revenue, decimal Cost, bool IsOriginalSale, int? UserId = null, int ProductId = 0);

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
                    sign * Math.Round(l.UnitCost * l.BaseQuantity, 4), d.Type == DocumentType.Sale && d.ReversalOfId is null && d.Status != DocumentStatus.Reversed,
                    d.PostedBy ?? d.CreatedBy, l.ProductId));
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

    /// <summary>
    /// Closing the day (or any period) per cash box and currency, from the books: the balance before the period, the
    /// money in (debits) and out (credits) within it, and the closing balance. Boxes without any amount are left out.
    /// </summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<CashBoxDayRow>> CashBoxDay(DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.ReportsView);
        if (from > to) throw new ArgumentOutOfRangeException(nameof(to), "The period end must not precede its start.");
        var start = from;
        using var db = factory.Create();
        var lines = await (from l in db.JournalLines
                           join e in db.JournalEntries on l.EntryId equals e.Id
                           join a in db.Accounts on l.AccountId equals a.Id
                           where a.Kind == AccountKind.CashBox && e.Date <= to
                           group l by new { a.Id, a.Name, l.Currency, Before = e.Date < start } into g
                           select new { g.Key.Id, g.Key.Name, g.Key.Currency, g.Key.Before,
                                        Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit) })
            .ToListAsync();
        return lines.GroupBy(x => new { x.Id, x.Name, x.Currency })
            .Select(g =>
            {
                var opening = g.Where(x => x.Before).Sum(x => x.Debit - x.Credit);
                var debit = g.Where(x => !x.Before).Sum(x => x.Debit);
                var credit = g.Where(x => !x.Before).Sum(x => x.Credit);
                return new CashBoxDayRow(g.Key.Id, g.Key.Name, g.Key.Currency, opening, debit, credit, opening + debit - credit);
            })
            .Where(r => r.Opening != 0 || r.In != 0 || r.Out != 0)
            .OrderBy(r => r.CashBox).ThenBy(r => r.Currency).ToList();
    }

    /// <summary>
    /// Products that hit an alert enabled on their card (docs/01 §7): the quantity limits on the stock of the sellable
    /// warehouses, stagnation since the last sale, the month's sales target, and expiry within the alert days.
    /// </summary>
    [Requires(Permissions.ReportsView)]
    public async Task<List<StockAlertRow>> StockAlerts(DateOnly? today = null)
    {
        ctx.Require(Permissions.ReportsView);
        var day = today ?? DateOnly.FromDateTime(DateTime.Today);
        using var db = factory.Create();
        var products = await db.Products.AsNoTracking()
            .Where(p => p.IsActive && p.Kind != ProductKind.Service
                        && (p.MinimumQuantityAlertEnabled || p.SafetyStockAlertEnabled || p.MaximumQuantityAlertEnabled
                            || p.StagnationAlertEnabled || p.MonthlySalesTargetEnabled || p.ExpiryEnabled))
            .Include(p => p.ExpiryBatches)
            .OrderBy(p => p.Name).ToListAsync();
        if (products.Count == 0) return [];
        var ids = products.Select(p => p.Id).ToList();

        var onHand = await (from b in db.StockBalances
                            join w in db.Warehouses on b.WarehouseId equals w.Id
                            where ids.Contains(b.ProductId) && w.Kind == WarehouseKind.Sellable
                            group b by b.ProductId into g
                            select new { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity);

        var sales = from m in db.StockMovements
                    join d in db.Documents on m.DocumentId equals d.Id
                    where ids.Contains(m.ProductId) && (d.Type == DocumentType.Sale || d.Type == DocumentType.SaleReturn)
                    select new { m.ProductId, d.Date, d.Type, d.Status, d.ReversalOfId, m.BaseQuantity };
        var lastSale = await sales.Where(x => x.Type == DocumentType.Sale && x.Status == DocumentStatus.Posted && x.ReversalOfId == null)
            .GroupBy(x => x.ProductId).Select(g => new { g.Key, Date = g.Max(x => x.Date) })
            .ToDictionaryAsync(x => x.Key, x => x.Date);
        var firstIn = await (from m in db.StockMovements
                             join d in db.Documents on m.DocumentId equals d.Id
                             where ids.Contains(m.ProductId) && m.BaseQuantity > 0
                             group d by m.ProductId into g
                             select new { g.Key, Date = g.Min(x => x.Date) })
            .ToDictionaryAsync(x => x.Key, x => x.Date);
        var monthStart = new DateOnly(day.Year, day.Month, 1);
        // Reversals move stock back, so the signed movements give the month's net sales (returns subtract).
        var soldThisMonth = await sales.Where(x => x.Date >= monthStart && x.Date <= day)
            .GroupBy(x => x.ProductId).Select(g => new { g.Key, Sold = -g.Sum(x => x.BaseQuantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Sold);

        var stockBatches = await (from s in db.StockBatches
                                  join b in db.BatchBalances on s.Id equals b.BatchId
                                  join w in db.Warehouses on b.WarehouseId equals w.Id
                                  where ids.Contains(s.ProductId) && s.ExpiryDate != null && w.Kind == WarehouseKind.Sellable
                                  group b by new { s.ProductId, s.BatchNo, s.ExpiryDate } into g
                                  select new { g.Key.ProductId, g.Key.BatchNo, g.Key.ExpiryDate, Quantity = g.Sum(x => x.Quantity) })
            .Where(x => x.Quantity > 0).ToListAsync();

        var rows = new List<StockAlertRow>();
        foreach (var p in products)
        {
            var qty = onHand.GetValueOrDefault(p.Id);
            void Add(StockAlertKind kind, decimal current, decimal limit, string? batch = null, DateOnly? expiry = null) =>
                rows.Add(new StockAlertRow(p.Id, p.Name, kind, current, limit, batch, expiry));

            if (p.MinimumQuantityAlertEnabled && qty <= p.MinimumQuantityAlertValue)
                Add(StockAlertKind.BelowMinimum, qty, p.MinimumQuantityAlertValue);
            if (p.SafetyStockAlertEnabled && qty <= p.SafetyStockAlertValue)
                Add(StockAlertKind.BelowSafety, qty, p.SafetyStockAlertValue);
            if (p.MaximumQuantityAlertEnabled && qty > p.MaximumQuantityAlertValue)
                Add(StockAlertKind.AboveMaximum, qty, p.MaximumQuantityAlertValue);
            // Stagnant: stock on hand and no sale for the alert days (since it first came in, if it never sold).
            if (p.StagnationAlertEnabled && qty > 0
                && (lastSale.TryGetValue(p.Id, out var since) || firstIn.TryGetValue(p.Id, out since))
                && day.DayNumber - since.DayNumber >= p.StagnationAlertDays)
                Add(StockAlertKind.Stagnant, day.DayNumber - since.DayNumber, p.StagnationAlertDays);
            if (p.MonthlySalesTargetEnabled && soldThisMonth.GetValueOrDefault(p.Id) < p.MonthlySalesTargetValue)
                Add(StockAlertKind.BelowSalesTarget, soldThisMonth.GetValueOrDefault(p.Id), p.MonthlySalesTargetValue);

            if (!p.ExpiryEnabled) continue;
            var dates = new List<(string? Batch, DateOnly Date, decimal Quantity)>();
            if (p.ExpiryMode == ExpiryMode.Single && p.SingleExpiryDate is { } single && qty > 0) dates.Add((null, single, qty));
            if (p.ExpiryMode == ExpiryMode.Multiple)
                dates.AddRange(p.ExpiryBatches.Where(b => b.ExpiryDate != null && b.AllocatedQuantity > 0)
                    .Select(b => (b.BatchNo, b.ExpiryDate!.Value, b.AllocatedQuantity)));
            dates.AddRange(stockBatches.Where(b => b.ProductId == p.Id)
                .Select(b => ((string?)b.BatchNo, b.ExpiryDate!.Value, b.Quantity)));
            foreach (var (batch, date, quantity) in dates.DistinctBy(x => (x.Batch, x.Date)).OrderBy(x => x.Date))
            {
                if (date < day) Add(StockAlertKind.Expired, quantity, p.ExpiryAlertDays, batch, date);
                else if (date.DayNumber - day.DayNumber <= p.ExpiryAlertDays) Add(StockAlertKind.ExpiringSoon, quantity, p.ExpiryAlertDays, batch, date);
            }
        }
        return rows.OrderBy(r => r.Alert).ThenBy(r => r.Product).ToList();
    }

    /// <summary>
    /// The count sheet of a warehouse: every active stocked product (services have no stock), optionally of one group, with
    /// the base quantity the books hold there, zero included, so what was counted can be compared with all of it.
    /// </summary>
    [Requires(Permissions.StockPost)]
    public async Task<List<CountSheetRow>> CountSheet(int warehouseId, int? groupId = null)
    {
        ctx.Require(Permissions.StockPost);
        using var db = factory.Create();
        var held = await db.StockBalances.Where(b => b.WarehouseId == warehouseId)
            .GroupBy(b => b.ProductId).Select(g => new { g.Key, Qty = g.Sum(b => b.Quantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Qty);
        var products = await db.Products.AsNoTracking()
            .Where(p => p.IsActive && p.Kind != ProductKind.Service && (groupId == null || p.GroupId == groupId))
            .Select(p => new { p.Id, p.Name, Group = p.Group != null ? p.Group.Name : null, p.TrackBatches,
                               Unit = p.Units.Where(u => u.IsBase).Select(u => new { u.Id, u.Name }).FirstOrDefault() })
            .OrderBy(p => p.Name).ToListAsync();
        return products.Where(p => p.Unit is not null)
            .Select(p => new CountSheetRow(p.Id, p.Name, p.Group, p.Unit!.Id, p.Unit.Name, held.GetValueOrDefault(p.Id), p.TrackBatches))
            .ToList();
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
                select new { d.Date, d.Id, d.Type, d.Number, Wh = w.Name, Party = d.CustomerName ?? d.Account!.Name,
                             m.BaseQuantity, m.UnitCost, MoveId = m.Id };
        var opening = await q.Where(x => x.Date < from).SumAsync(x => (decimal?)x.BaseQuantity) ?? 0;
        var rows = await q.Where(x => x.Date >= from && x.Date <= to).OrderBy(x => x.Date).ThenBy(x => x.MoveId).ToListAsync();
        var running = opening;
        var result = new List<MovementRow> { new(from, 0, DocumentType.OpeningStock, null, "", null, 0, 0, opening, null) };
        foreach (var r in rows)
        {
            running += r.BaseQuantity;
            result.Add(new MovementRow(r.Date, r.Id, r.Type, r.Number, r.Wh, r.Party, Math.Max(r.BaseQuantity, 0), Math.Max(-r.BaseQuantity, 0), running,
                seeCost ? r.UnitCost : null));
        }
        return result;
    }

    /// <summary>
    /// A product's statement: its movements as <see cref="ItemMovement"/> gives them, the quantities they add up to, its
    /// average cost and stock value now (in the warehouse, or all of them), and its sales and profit in the period.
    /// </summary>
    [Requires(Permissions.ReportsView)]
    public async Task<ProductStatementData?> ProductStatement(int productId, DateOnly from, DateOnly to, int? warehouseId = null)
    {
        ctx.Require(Permissions.ReportsView);
        var seeCost = ctx.Has(Permissions.CostProfitView);
        using var db = factory.Create();
        var product = await db.Products.AsNoTracking().Where(p => p.Id == productId)
            .Select(p => new { p.Name, Unit = p.Units.Where(u => u.Factor == 1).Select(u => u.Name).FirstOrDefault() }).SingleOrDefaultAsync();
        if (product is null) return null;
        var rows = await ItemMovement(productId, from, to, warehouseId);
        var stock = await db.StockBalances.Where(b => b.ProductId == productId && (warehouseId == null || b.WarehouseId == warehouseId))
            .GroupBy(b => 1).Select(g => new { Quantity = g.Sum(x => x.Quantity), Value = g.Sum(x => x.Value) }).SingleOrDefaultAsync();
        var sold = (await SaleLines(from, to)).Where(l => l.ProductId == productId).ToList();
        var cost = sold.Sum(l => l.Cost);
        var net = sold.Sum(l => l.Revenue);
        return new ProductStatementData(product.Name, product.Unit, rows[0].Balance, rows.Sum(r => r.In), rows.Sum(r => r.Out), rows[^1].Balance,
            seeCost ? (stock is { Quantity: not 0 } ? Math.Round(stock.Value / stock.Quantity, 4) : 0) : null, seeCost ? stock?.Value ?? 0 : null,
            sold.Sum(l => l.Quantity), net, seeCost ? cost : null, seeCost ? net - cost : null, rows);
    }

    /// <summary>
    /// Profit and costs by month or year: sales after returns, the cost of what was sold, the expenses booked to expense
    /// accounts (dollar amounts at their document's rate) and the net profit; every month or year with either shows.
    /// </summary>
    [Requires(Permissions.CostProfitView)]
    public async Task<List<PeriodProfitRow>> PeriodProfit(PeriodBy by, DateOnly from, DateOnly to)
    {
        ctx.Require(Permissions.CostProfitView);
        ctx.Require(Permissions.ReportsView);
        string Key(DateOnly d) => by == PeriodBy.Year
            ? d.Year.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : d.ToString("yyyy/MM", System.Globalization.CultureInfo.InvariantCulture);
        var sales = (await SaleLines(from, to)).GroupBy(l => Key(l.Date))
            .ToDictionary(g => g.Key, g => (Net: g.Sum(x => x.Revenue), Cost: g.Sum(x => x.Cost)));
        using var db = factory.Create();
        var (start, end) = (from, to);
        var lines = await (from l in db.JournalLines
                           join e in db.JournalEntries on l.EntryId equals e.Id
                           join a in db.Accounts on l.AccountId equals a.Id
                           join d in db.Documents on e.DocumentId equals d.Id
                           where a.Kind == AccountKind.Expense && e.Date >= start && e.Date <= end
                           select new { e.Date, l.Currency, l.Debit, l.Credit, d.ExchangeRate }).ToListAsync();
        var expenses = lines.GroupBy(x => Key(x.Date))
            .ToDictionary(g => g.Key, g => g.Sum(x => (x.Debit - x.Credit) * (x.Currency == Currency.USD ? x.ExchangeRate : 1)));
        return sales.Keys.Union(expenses.Keys).Order(StringComparer.Ordinal).Select(k =>
        {
            // Whole dinars, as every dinar shows in a table (dollar expenses at their rate leave fractions).
            var (net, cost) = sales.GetValueOrDefault(k);
            (net, cost) = (Math.Round(net, 0), Math.Round(cost, 0));
            var spent = Math.Round(expenses.GetValueOrDefault(k), 0);
            var gross = net - cost;
            return new PeriodProfitRow(k, net, cost, gross, spent, gross - spent, net == 0 ? null : Math.Round((gross - spent) / net * 100, 2));
        }).ToList();
    }

    private static string? Amount(string? stored) =>
        decimal.TryParse(stored, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? v.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture) : stored;

    /// <summary>The plan is stored as "count x financed amount"; the amount gets grouped digits and the screen words it.</summary>
    private static string? Plan(string? stored) =>
        stored?.Split(" x ") is [var count, var amount] ? $"{count} x {Amount(amount)}" : stored;

    [Requires(Permissions.UsersManage)]
    public async Task<List<AuditRow>> Audit(DateOnly from, DateOnly to, int? userId = null)
    {
        ctx.Require(Permissions.UsersManage);
        using var db = factory.Create();
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var rows = await (from a in db.AuditLog.AsNoTracking()
                          join u in db.Users on a.UserId equals u.Id into us
                          from u in us.DefaultIfEmpty()
                          join d in db.Documents on a.DocumentId equals d.Id into ds
                          from d in ds.DefaultIfEmpty()
                          where a.At >= start && a.At < end && (userId == null || a.UserId == userId)
                          orderby a.Id descending
                          select new { a.At, User = u != null ? u.Name : null, a.Action, Type = (DocumentType?)d.Type, d.Number,
                                       a.Reason, a.Before, a.After, a.DocumentId, a.Entity, a.Record })
            .Take(2000).ToListAsync();
        return rows.Select(r =>
        {
            var action = Enum.TryParse<AuditAction>(r.Action, out var parsed) && Enum.IsDefined(parsed) ? parsed : AuditAction.Other;
            // The document's type and number have their own columns; the stored "Sale #5" text repeats them in English.
            AuditEntity? entity = Enum.TryParse<AuditEntity>(r.Entity, out var en) && Enum.IsDefined(en) ? en : null;
            // A deleted draft names its document type in Record; it shows in the document column, as for the other document entries.
            var type = r.Type ?? (entity == AuditEntity.Document && Enum.TryParse<DocumentType>(r.Record, out var dt) ? dt : null);
            var record = entity == AuditEntity.Document ? null : r.Record;
            var user = r.User ?? "";
            return action switch
            {
                AuditAction.Post => new AuditRow(r.At, user, action, null, null, type, r.Number, null, null, null, null, r.DocumentId),
                AuditAction.Reverse => new AuditRow(r.At, user, action, null, null, type, r.Number, null, r.Reason, null, r.After, r.DocumentId),
                AuditAction.PriceChange => new AuditRow(r.At, user, action, null, null, type, r.Number, r.Reason, null, Amount(r.Before), Amount(r.After), r.DocumentId),
                AuditAction.PlanCreate => new AuditRow(r.At, user, action, null, null, type, r.Number, null, r.Reason, null, Plan(r.After), r.DocumentId),
                _ => new AuditRow(r.At, user, action, entity, record, type, r.Number, null, r.Reason, r.Before, r.After, r.DocumentId),
            };
        }).ToList();
    }
}
