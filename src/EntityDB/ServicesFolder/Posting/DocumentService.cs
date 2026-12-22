using System.Data;
using System.Globalization;
using Domain;
using Domain.Models;
using Domain.Posting;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.Posting;

public sealed record PostResult(int DocumentId, long Number);
/// <summary>A sale that would take its customer past the credit limit: the limit, what they owe now and after it, in dinars.</summary>
/// <summary>A credit sale past the customer's limit: the limit, the debt before and after it, and whether the shop refuses it.</summary>
public sealed record CreditWarning(decimal Limit, decimal Owed, decimal After, bool Refuses = false);

/// <summary>A product's price on the account's latest posted invoice, in that packaging: the price, the discount off each unit, and the invoice.</summary>
public sealed record LastPrice(decimal Price, decimal UnitDiscount, Currency Currency, DateOnly Date, long? Number);

public sealed record DocRow(int Id, DocumentType Type, DocumentStatus Status, long? Number, DateOnly Date, string? AccountName,
    Currency Currency, decimal Total, decimal Paid, decimal Remaining, int? ReversalOfId, int? SourceDocumentId);

/// <summary>
/// Documents and their posting (docs/02 principles 2–5, docs/03 posting rules). Drafts are edited freely;
/// posting runs in one transaction with a fixed lock order — documents by id (the document, its source,
/// the invoices it pays), account balances, stock balances, batch balances, the number sequence last —
/// then re-checks, writes movements and a balanced entry, and commits. Posted documents are only reversed.
/// </summary>
public sealed class DocumentService(AppDbContextFactory factory, UserContext ctx, ExchangeRateDataServices rates)
{
    private static string[] AllDocPermissions => [.. DocumentPermissions.All];

    public static bool IsVoucher(DocumentType t) => t is DocumentType.Receipt or DocumentType.Payment or DocumentType.Expense or DocumentType.Income
        or DocumentType.AccountOpening or DocumentType.InstallmentDiscount or DocumentType.AccountTransfer;

    private static string? CleanCustomerText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ── reading ──────────────────────────────────────────────────

    /// <summary>A document with its lines; cost fields are hidden from users without CostProfit.View.</summary>
    [Exempt("read-only lookup; costs masked without CostProfit.View")]
    public async Task<Document?> Get(int id)
    {
        using var db = factory.Create();
        var d = await db.Documents.AsNoTracking()
            .Include(x => x.Lines).ThenInclude(l => l.Product)
            .Include(x => x.Lines).ThenInclude(l => l.Unit)
            .Include(x => x.Applications)
            .Include(x => x.Account)
            .Include(x => x.TargetAccount)
            .Include(x => x.Warehouse)
            .Include(x => x.TargetWarehouse)
            .Include(x => x.CashBox)
            .SingleOrDefaultAsync(x => x.Id == id);
        if (d is not null && !ctx.Has(Permissions.CostProfitView)) foreach (var l in d.Lines) l.UnitCost = 0;
        return d;
    }

    [Exempt("read-only current account balance")]
    public async Task<Dictionary<Currency, decimal>> AccountBalances(int accountId)
    {
        using var db = factory.Create();
        return await db.AccountBalances.AsNoTracking().Where(b => b.AccountId == accountId)
            .ToDictionaryAsync(b => b.Currency, b => b.Balance);
    }

    /// <summary>
    /// An account's balance per currency just before a posted document's first entry (posting order) and just
    /// after it, so a voucher shows the balances of its own moment even when later documents exist.
    /// </summary>
    [Requires(Permissions.ReportsView)]
    public async Task<Dictionary<Currency, (decimal Before, decimal After)>> BalancesAround(int accountId, int documentId)
    {
        ctx.Require(Permissions.ReportsView);
        using var db = factory.Create();
        var first = await db.JournalEntries.Where(e => e.DocumentId == documentId).MinAsync(e => (int?)e.Id);
        if (first is null) return [];
        var lines = db.JournalLines.Where(l => l.AccountId == accountId);
        var before = await lines.Where(l => l.EntryId < first)
            .GroupBy(l => l.Currency).Select(g => new { g.Key, B = g.Sum(l => l.Debit - l.Credit) })
            .ToDictionaryAsync(x => x.Key, x => x.B);
        var own = await lines.Where(l => db.JournalEntries.Any(e => e.Id == l.EntryId && e.DocumentId == documentId))
            .GroupBy(l => l.Currency).Select(g => new { g.Key, B = g.Sum(l => l.Debit - l.Credit) })
            .ToDictionaryAsync(x => x.Key, x => x.B);
        return Enum.GetValues<Currency>().ToDictionary(c => c,
            c => (before.GetValueOrDefault(c), before.GetValueOrDefault(c) + own.GetValueOrDefault(c)));
    }

    [Exempt("read-only purchase history lookup")]
    public async Task<bool> CustomerBoughtProduct(int accountId, int productId)
    {
        using var db = factory.Create();
        return await db.DocumentLines.AsNoTracking()
            .Join(db.Documents.Where(d => d.Type == DocumentType.Sale && d.Status == DocumentStatus.Posted
                && d.AccountId == accountId), l => l.DocumentId, d => d.Id, (l, _) => l)
            .AnyAsync(l => l.ProductId == productId);
    }

    [Exempt("read-only lookup")]
    public async Task<List<DocRow>> List(DocumentType? type = null, DateOnly? from = null, DateOnly? to = null, int? accountId = null,
        string? search = null, int take = 300, bool includeDrafts = true)
    {
        using var db = factory.Create();
        var q = db.Documents.AsNoTracking().Where(d => d.ReversalOfId == null);
        if (type is not null) q = q.Where(d => d.Type == type);
        if (!includeDrafts) q = q.Where(d => d.Status != DocumentStatus.Draft);
        if (from is not null) q = q.Where(d => d.Date >= from);
        if (to is not null) q = q.Where(d => d.Date <= to);
        if (accountId is not null) q = q.Where(d => d.AccountId == accountId);
        if (!string.IsNullOrWhiteSpace(search) && long.TryParse(search.Trim(), out var n)) q = q.Where(d => d.Number == n);
        var docs = await q.OrderByDescending(d => d.Date).ThenByDescending(d => d.Id).Take(take)
            .Select(d => new { d.Id, d.Type, d.Status, d.Number, d.Date, Name = d.CustomerName ?? d.Account!.Name, d.Currency,
                Total = d.Lines.Sum(l => (decimal?)l.NetAmount) ?? 0, d.Paid, d.Amount, d.ReversalOfId, d.SourceDocumentId })
            .ToListAsync();
        var remaining = await RemainingMap(db, docs.Where(d => d.Status == DocumentStatus.Posted && d.Type is DocumentType.Sale or DocumentType.Purchase)
            .Select(d => d.Id).ToList());
        return docs.Select(d => new DocRow(d.Id, d.Type, d.Status, d.Number, d.Date, d.Name, d.Currency,
            IsVoucher(d.Type) ? d.Amount : d.Total, d.Paid, remaining.GetValueOrDefault(d.Id), d.ReversalOfId, d.SourceDocumentId)).ToList();
    }

    /// <summary>
    /// Posted invoices of an account with a remaining balance, oldest first (for voucher allocation).
    /// An invoice's own remaining ignores vouchers that were not allocated to it, so the remainings are capped by what
    /// the account really owes in the books: the debt sits on the newest invoices, unallocated payments settle the
    /// oldest first (as in the aging report). An account that owes nothing lists no open invoice.
    /// </summary>
    [Exempt("read-only lookup")]
    public async Task<List<DocRow>> OpenInvoices(int accountId, Currency currency, DocumentType invoiceType)
    {
        var rows = await List(invoiceType, accountId: accountId, take: 1000, includeDrafts: false);
        var open = rows.Where(r => r.Status == DocumentStatus.Posted && r.Currency == currency && r.Remaining > 0)
            .OrderByDescending(r => r.Date).ThenByDescending(r => r.Id).ToList();
        using var db = factory.Create();
        var balance = await db.AccountBalances.Where(b => b.AccountId == accountId && b.Currency == currency)
            .Select(b => (decimal?)b.Balance).SingleOrDefaultAsync() ?? 0;
        // Debit minus credit: a customer owes a debit balance on sales, the business owes a supplier a credit one.
        var owed = Math.Max(0, invoiceType == DocumentType.Purchase ? -balance : balance);
        var capped = new List<DocRow>();
        foreach (var r in open)
        {
            if (owed <= 0) break;
            var part = Math.Min(r.Remaining, owed);
            owed -= part;
            capped.Add(r with { Remaining = part });
        }
        return capped.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList();
    }

    /// <summary>Remaining of posted invoices: net − paid on the invoice − allocations of posted vouchers − net posted returns.</summary>
    internal static async Task<Dictionary<int, decimal>> RemainingMap(AppDbContext db, List<int> invoiceIds)
    {
        if (invoiceIds.Count == 0) return [];
        var net = await db.Documents.Where(d => invoiceIds.Contains(d.Id))
            .Select(d => new { d.Id, Net = d.Lines.Sum(l => (decimal?)l.NetAmount) ?? 0, d.Paid }).ToListAsync();
        var applied = await db.PaymentApplications.Where(a => invoiceIds.Contains(a.DocumentId))
            .Join(db.Documents.Where(v => v.Status == DocumentStatus.Posted), a => a.VoucherId, v => v.Id, (a, v) => a)
            .GroupBy(a => a.DocumentId).Select(g => new { g.Key, Sum = g.Sum(a => a.Amount) }).ToListAsync();
        var returns = await db.Documents.Where(r => r.SourceDocumentId != null && invoiceIds.Contains(r.SourceDocumentId.Value)
                && r.Status == DocumentStatus.Posted && (r.Type == DocumentType.SaleReturn || r.Type == DocumentType.PurchaseReturn))
            .Select(r => new { Id = r.SourceDocumentId!.Value, Net = (r.Lines.Sum(l => (decimal?)l.NetAmount) ?? 0) - r.Paid })
            .ToListAsync();
        return net.ToDictionary(x => x.Id, x => x.Net - x.Paid
            - (applied.FirstOrDefault(a => a.Key == x.Id)?.Sum ?? 0)
            - returns.Where(r => r.Id == x.Id).Sum(r => r.Net));
    }

    // ── drafts ───────────────────────────────────────────────────

    /// <summary>Creates or updates a draft and recomputes its lines. Posted documents cannot be edited.</summary>
    [RequiresAny(Permissions.SalesPost, Permissions.PurchasesPost, Permissions.StockPost, Permissions.ReceiptPost,
        Permissions.VouchersPost, Permissions.InstallmentsManage, Permissions.InstallmentsDiscount, Permissions.AccountTransferPost)]
    public async Task<Result<int>> SaveDraft(Document input)
    {
        ctx.RequireAny(AllDocPermissions);
        if (input is null || !Enum.IsDefined(input.Type)) return Result<int>.Fail(ResultCode.Invalid);
        ctx.Require(DocumentPermissions.For(input.Type));
        return await Persist.Guard(async () =>
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync();
            Document d;
            if (input.Id == 0)
            {
                d = new Document { Type = input.Type, CreatedBy = ctx.UserId };
                db.Documents.Add(d);
            }
            else
            {
                var found = await db.Documents.Include(x => x.Lines).Include(x => x.Applications).SingleOrDefaultAsync(x => x.Id == input.Id);
                if (found is null) return Result<int>.Fail(ResultCode.NotFound);
                if (found.Status != DocumentStatus.Draft) return Result<int>.Fail(ResultCode.Rejected, "Err_PostedReadOnly");
                if (found.Type != input.Type) return Result<int>.Fail(ResultCode.Invalid);
                d = found;
                db.DocumentLines.RemoveRange(d.Lines);
                db.PaymentApplications.RemoveRange(d.Applications);
                d.Lines.Clear();
                d.Applications.Clear();
            }

            var invalid = await ApplyHeader(db, d, input);
            if (invalid is not null) return Result<int>.From(invalid);
            invalid = IsVoucher(d.Type) ? ApplyApplications(d, input) : await ApplyLines(db, d, input);
            if (invalid is not null) return Result<int>.From(invalid);

            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result<int>.Ok(d.Id);
        });
    }

    [RequiresAny(Permissions.SalesPost, Permissions.PurchasesPost, Permissions.StockPost, Permissions.ReceiptPost,
        Permissions.VouchersPost, Permissions.InstallmentsManage, Permissions.InstallmentsDiscount, Permissions.AccountTransferPost)]
    public async Task<Result> DeleteDraft(int id)
    {
        ctx.RequireAny(AllDocPermissions);
        return await Persist.Guard(async () =>
        {
            using var db = factory.Create();
            var d = await db.Documents.Include(x => x.Lines).Include(x => x.Applications).Include(x => x.Account)
                .SingleOrDefaultAsync(x => x.Id == id);
            if (d is null) return Result.Fail(ResultCode.NotFound);
            ctx.Require(DocumentPermissions.For(d.Type));
            if (d.Status != DocumentStatus.Draft) return Result.Fail(ResultCode.Rejected, "Err_PostedReadOnly");
            // The draft goes, so the log keeps what it was (it cannot point at a document that no longer exists).
            var amount = d.Lines.Count > 0 ? d.LinesNet : d.Amount;
            db.AuditLog.Add(new AuditEntry
            {
                UserId = ctx.UserId, At = DateTime.Now, Action = "DeleteDraft", Entity = "Document", Record = d.Type.ToString(),
                Before = $"Date={d.Date:yyyy/MM/dd}\nAccount={d.CustomerName ?? d.Account?.Name}\nLines={d.Lines.Count}\nAmount={amount.ToString("0.####", CultureInfo.InvariantCulture)}",
            });
            db.DocumentLines.RemoveRange(d.Lines);
            db.PaymentApplications.RemoveRange(d.Applications);
            db.Documents.Remove(d);
            return await Persist.Save(db);
        });
    }

    /// <summary>Accounts an account transfer may give from or receive into (system accounts excluded).</summary>
    private static readonly AccountKind[] TransferKinds =
        [AccountKind.Customer, AccountKind.Supplier, AccountKind.CashBox, AccountKind.Expense];

    private async Task<Result?> ApplyHeader(AppDbContext db, Document d, Document i)
    {
        d.Date = i.Date == default ? DateOnly.FromDateTime(DateTime.Today) : i.Date;
        if (d.Date > DateOnly.FromDateTime(DateTime.Today)) return Result.Fail(ResultCode.Invalid, "Err_FutureDate");
        d.AccountId = i.AccountId;
        var storesCustomerContact = d.Type is DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation;
        // A purchase names a registered supplier, but keeps the phone and address typed on it (a delivery address, another number).
        var storesContact = storesCustomerContact || d.Type is DocumentType.Purchase or DocumentType.PurchaseReturn;
        d.CustomerName = storesCustomerContact ? CleanCustomerText(i.CustomerName) : null;
        d.CustomerPhone = storesContact ? CleanCustomerText(i.CustomerPhone) : null;
        d.CustomerAddress = storesContact ? CleanCustomerText(i.CustomerAddress) : null;
        d.WarehouseId = i.WarehouseId;
        d.TargetWarehouseId = i.TargetWarehouseId;
        d.CashBoxId = i.CashBoxId;
        d.Currency = Enum.IsDefined(i.Currency) ? i.Currency : Currency.IQD;
        d.ExchangeRate = 1; // fixed from the rate table when posted (docs/01 §2)
        d.PriceLevel = i.PriceLevel;
        d.HeaderDiscount = i.HeaderDiscount;
        d.Paid = i.Paid;
        d.Amount = i.Amount;
        var transfer = d.Type == DocumentType.AccountTransfer;
        d.TargetAccountId = transfer ? i.TargetAccountId : null;
        d.UsdAmount = transfer ? i.UsdAmount : 0;
        if (transfer)
        {
            // Dinars in Amount and dollars in UsdAmount, each moved in its own currency: no cash box, no exchange.
            d.Currency = Currency.IQD;
            d.CashBoxId = null;
        }
        d.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes.Trim();
        d.Reason = string.IsNullOrWhiteSpace(i.Reason) ? null : i.Reason.Trim();
        d.SourceDocumentId = i.SourceDocumentId;

        if (d.CustomerName?.Length > 200 || d.CustomerPhone?.Length > 40 || d.CustomerAddress?.Length > 300)
            return Result.Fail(ResultCode.Invalid);
        if (d.HeaderDiscount < 0 || d.Paid < 0) return Result.Fail(ResultCode.Invalid, "Err_NegativeAmount");
        if (d.Paid > 0 && d.CashBoxId is null) return Result.Fail(ResultCode.Invalid, "Err_CashBoxRequired");
        if (d.CashBoxId is not null && !await db.Accounts.AnyAsync(a => a.Id == d.CashBoxId && a.Kind == AccountKind.CashBox && a.IsActive))
            return Result.Fail(ResultCode.Invalid, "Err_CashBoxRequired");
        // A cashier works only with their own cash box: payments on invoices, refunds, vouchers.
        if (await TouchesOtherCashBox(db, d)) return Result.Fail(ResultCode.Rejected, "Err_OwnCashBoxOnly");

        AccountKind[]? kinds = d.Type switch
        {
            DocumentType.Sale or DocumentType.SaleReturn or DocumentType.Quotation or DocumentType.InstallmentDiscount => [AccountKind.Customer],
            DocumentType.Purchase or DocumentType.PurchaseReturn => [AccountKind.Supplier],
            DocumentType.Expense => [AccountKind.Expense],
            DocumentType.Income => [AccountKind.Revenue],
            DocumentType.Receipt or DocumentType.Payment or DocumentType.AccountOpening =>
                [AccountKind.Customer, AccountKind.Supplier, AccountKind.Expense, AccountKind.CashBox],
            DocumentType.StockIn or DocumentType.StockOut => [AccountKind.Customer, AccountKind.Supplier, AccountKind.Expense],
            DocumentType.AccountTransfer => TransferKinds,
            _ => null,
        };
        if (kinds is not null)
        {
            var acc = d.AccountId is null ? null : await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == d.AccountId);
            if (acc is null || !kinds.Contains(acc.Kind) || !acc.IsActive) return Result.Fail(ResultCode.Invalid, "Err_AccountRequired");
            if (d.CashBoxId == acc.Id) return Result.Fail(ResultCode.Invalid, "Err_AccountRequired");
            if (transfer && acc.IsSystem) return Result.Fail(ResultCode.Invalid, "Err_AccountRequired");
            // stock in and out need a real counterparty: the cash customer would be left owed or owing the goods' value
            if (d.Type is DocumentType.StockIn or DocumentType.StockOut && acc.SystemCode == SystemAccounts.CashCustomer)
                return Result.Fail(ResultCode.Invalid, "Err_AccountRequired");
        }
        if (transfer)
        {
            var target = d.TargetAccountId is null ? null
                : await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == d.TargetAccountId);
            if (target is null || !TransferKinds.Contains(target.Kind) || !target.IsActive || target.IsSystem)
                return Result.Fail(ResultCode.Invalid, "Err_TargetAccountRequired");
            if (target.Id == d.AccountId) return Result.Fail(ResultCode.Invalid, "Err_TransferSameAccount");
        }

        if (!IsVoucher(d.Type))
        {
            var wh = d.WarehouseId is null ? null : await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == d.WarehouseId);
            if (wh is null || wh.Kind != WarehouseKind.Sellable || !wh.IsActive) return Result.Fail(ResultCode.Invalid, "Err_WarehouseRequired");
        }
        if (d.Type == DocumentType.Transfer)
        {
            var target = d.TargetWarehouseId is null ? null : await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == d.TargetWarehouseId);
            if (target is null || target.Kind != WarehouseKind.Sellable || !target.IsActive) return Result.Fail(ResultCode.Invalid, "Err_TargetRequired");
            if (target.Id == d.WarehouseId) return Result.Fail(ResultCode.Invalid, "Err_SameWarehouse");
        }
        else if (d.Type == DocumentType.Damage)
        {
            d.TargetWarehouseId ??= await db.Warehouses.Where(w => w.SystemCode == SystemWarehouses.Damaged).Select(w => (int?)w.Id).SingleAsync();
            if (!await db.Warehouses.AnyAsync(w => w.Id == d.TargetWarehouseId && w.Kind == WarehouseKind.Damaged && w.IsActive))
                return Result.Fail(ResultCode.Invalid, "Err_TargetRequired");
        }
        else d.TargetWarehouseId = null;

        if (IsVoucher(d.Type))
        {
            if (d.Type is DocumentType.Receipt or DocumentType.Payment or DocumentType.Expense or DocumentType.Income && d.CashBoxId is null)
                return Result.Fail(ResultCode.Invalid, "Err_CashBoxRequired");
            if (transfer)
            {
                if (d.Amount < 0 || d.UsdAmount < 0) return Result.Fail(ResultCode.Invalid, "Err_NegativeAmount");
                if (d.Amount == 0 && d.UsdAmount == 0) return Result.Fail(ResultCode.Invalid, "Err_AmountRequired");
            }
            else if (d.Type == DocumentType.AccountOpening ? d.Amount == 0 : d.Amount <= 0)
                return Result.Fail(ResultCode.Invalid, "Err_AmountRequired");
            d.Paid = 0;
            d.HeaderDiscount = 0;
        }
        if (d.Type is DocumentType.PurchaseReturn or DocumentType.InstallmentDiscount && d.SourceDocumentId is null)
            return Result.Fail(ResultCode.Invalid, "Err_SourceRequired");
        return null;
    }

    private static async Task<Result?> ApplyLines(AppDbContext db, Document d, Document i)
    {
        if (i.Lines is null || i.Lines.Count == 0) return Result.Fail(ResultCode.Invalid, "Err_NoLines");
        var isReturn = d.Type is DocumentType.SaleReturn or DocumentType.PurchaseReturn;
        Dictionary<int, DocumentLine> sources = [];
        if (isReturn && (d.Type == DocumentType.PurchaseReturn || d.SourceDocumentId is not null))
        {
            var sourceType = d.Type == DocumentType.SaleReturn ? DocumentType.Sale : DocumentType.Purchase;
            var src = await db.Documents.AsNoTracking().Include(x => x.Lines)
                .SingleOrDefaultAsync(x => x.Id == d.SourceDocumentId && x.Type == sourceType && x.Status == DocumentStatus.Posted);
            if (src is null || src.AccountId != d.AccountId) return Result.Fail(ResultCode.Invalid, "Err_SourceRequired");
            if (d.Type == DocumentType.PurchaseReturn) d.Currency = src.Currency;
            sources = src.Lines.ToDictionary(l => l.Id);
        }
        if (isReturn) d.HeaderDiscount = 0;

        var gross = new List<decimal>();
        var usedSources = new HashSet<int>();
        foreach (var il in i.Lines)
        {
            DocumentLine? s = null;
            if (d.Type == DocumentType.PurchaseReturn
                && (il.SourceLineId is null || !sources.TryGetValue(il.SourceLineId.Value, out s) || !usedSources.Add(s.Id)))
                return Result.Fail(ResultCode.Invalid, "Err_SourceLineRequired");
            if (d.Type == DocumentType.SaleReturn && il.SourceLineId is int sourceLineId
                && !sources.TryGetValue(sourceLineId, out s))
                return Result.Fail(ResultCode.Invalid, "Err_SourceLineRequired");
            // A return line uses the original line's packaging and factor.
            var unitId = s?.UnitId ?? il.UnitId;
            var unit = await db.ProductUnits.AsNoTracking().Include(u => u.Product).SingleOrDefaultAsync(u => u.Id == unitId);
            if (unit is null || unit.ProductId != (s?.ProductId ?? il.ProductId)) return Result.Fail(ResultCode.Invalid, "Err_UnitRequired");
            if (!isReturn && (!unit.IsActive || !unit.Product!.IsActive)) return Result.Fail(ResultCode.Invalid, "Err_InactiveProduct", unit.Product!.Name);
            var stocked = unit.Product!.Kind != ProductKind.Service;
            // A service is sold, never stocked or bought as goods: buying one is an expense voucher, not a purchase line.
            if (!stocked && d.Type is not (DocumentType.Sale or DocumentType.Quotation or DocumentType.SaleReturn))
                return Result.Fail(ResultCode.Invalid, "Err_ServiceNoStock", unit.Product.Name);
            var qtyOk = d.Type == DocumentType.StockAdjustment ? il.Quantity != 0 : il.Quantity > 0;
            if (!qtyOk) return Result.Fail(ResultCode.Invalid, "Err_QuantityPositive");
            if (il.Price < 0 || il.LineDiscount < 0 || il.LineDiscount > il.Price) return Result.Fail(ResultCode.Invalid, "Err_NegativeAmount");

            var factor = s?.Factor ?? unit.Factor;
            var line = new DocumentLine
            {
                ProductId = unit.ProductId, UnitId = unit.Id, Factor = factor, Quantity = il.Quantity,
                BaseQuantity = Calc.R(il.Quantity * factor), Price = il.Price, LineDiscount = il.LineDiscount,
                BatchNo = string.IsNullOrWhiteSpace(il.BatchNo) ? null : il.BatchNo.Trim(), ExpiryDate = il.ExpiryDate,
                BatchId = il.BatchId, SourceLineId = s?.Id, ToDamaged = d.Type == DocumentType.SaleReturn && il.ToDamaged && stocked,
            };
            if (s is not null) line.BatchId = s.BatchId;
            if (s is not null && d.Type == DocumentType.PurchaseReturn)
            {
                // Return price = original line value after the header discount (docs/01 §2), per packaging unit.
                line.Price = s.Quantity == 0 ? 0 : Calc.R(s.NetAmount / s.Quantity);
                line.LineDiscount = 0;
            }
            if (d.Type == DocumentType.SaleReturn)
            {
                line.NetAmount = Calc.LineGross(line.Quantity, line.Price, line.LineDiscount);
                // Returned against an invoice line: the refund is at most what the customer paid for it (its net after
                // the line and invoice discounts, docs/سجل-الإصلاح.md); a lower refund (damaged goods) stays as typed.
                if (s is not null && s.Quantity > 0)
                {
                    var paid = line.Quantity == s.Quantity ? s.NetAmount : Calc.R(s.NetAmount * line.Quantity / s.Quantity);
                    if (line.NetAmount >= paid)
                    {
                        line.Price = Calc.R(s.NetAmount / s.Quantity);
                        line.LineDiscount = 0;
                        line.NetAmount = paid;
                        await FinalReturnNet(db, s, line, d.Type);
                    }
                }
            }
            else if (s is not null)
            {
                line.NetAmount = line.Quantity == s.Quantity ? s.NetAmount : Calc.R(s.NetAmount * line.Quantity / s.Quantity);
                await FinalReturnNet(db, s, line, d.Type);
            }
            else gross.Add(d.Type == DocumentType.StockAdjustment ? 0 : Calc.LineGross(line.Quantity, line.Price, line.LineDiscount));
            d.Lines.Add(line);
        }
        if (!isReturn)
        {
            if (d.HeaderDiscount > gross.Sum()) return Result.Fail(ResultCode.Invalid, "Err_DiscountTooLarge");
            var net = Calc.DistributeHeaderDiscount(gross, d.HeaderDiscount);
            for (var k = 0; k < d.Lines.Count; k++) d.Lines[k].NetAmount = net[k];
        }
        if (d.Paid > d.Lines.Sum(l => l.NetAmount)) return Result.Fail(ResultCode.Invalid, "Err_PaidTooLarge");
        return null;
    }

    private static Result? ApplyApplications(Document d, Document i)
    {
        if (d.Type == DocumentType.InstallmentDiscount)
        {
            d.Applications.Add(new PaymentApplication { DocumentId = d.SourceDocumentId!.Value, Amount = d.Amount });
            return null;
        }
        if (d.Type is not (DocumentType.Receipt or DocumentType.Payment)) return null;
        var apps = i.Applications ?? [];
        if (apps.Any(a => a.Amount <= 0)) return Result.Fail(ResultCode.Invalid, "Err_AmountRequired");
        if (apps.Sum(a => a.Amount) > d.Amount) return Result.Fail(ResultCode.Invalid, "Err_AllocationTooLarge");
        foreach (var a in apps.GroupBy(a => a.DocumentId))
            d.Applications.Add(new PaymentApplication { DocumentId = a.Key, Amount = a.Sum(x => x.Amount) });
        return null;
    }

    // ── posting ──────────────────────────────────────────────────

    /// <summary>Posts a draft. The same <paramref name="key"/> sent again returns the first result instead of
    /// posting twice. Deadlocks are retried internally (up to 3 times), then reported as a conflict.</summary>
    [RequiresAny(Permissions.SalesPost, Permissions.PurchasesPost, Permissions.StockPost, Permissions.ReceiptPost,
        Permissions.VouchersPost, Permissions.InstallmentsManage, Permissions.InstallmentsDiscount, Permissions.AccountTransferPost)]
    public async Task<Result<PostResult>> Post(int id, string? key = null)
    {
        ctx.RequireAny(AllDocPermissions);
        for (var attempt = 1; ; attempt++)
        {
            try { return await PostOnce(id, key); }
            catch (Exception ex) when (SqlErrors.IsDeadlock(ex) && attempt <= 3) { await Task.Delay(25 * attempt + Random.Shared.Next(25)); }
            catch (Exception ex) when (SqlErrors.IsDeadlock(ex) || ex is DbUpdateConcurrencyException) { return Result<PostResult>.Fail(ResultCode.Conflict, "Err_TryAgain"); }
            catch (Exception ex) when (SqlErrors.IsUnique(ex) && key is not null) { return await ByKey(key, id); }
        }
    }

    private async Task<Result<PostResult>> ByKey(string key, int id)
    {
        using var db = factory.Create();
        var done = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.IdempotencyKey == key);
        return done is not null && done.Id == id
            ? Result<PostResult>.Ok(new PostResult(done.Id, done.Number ?? 0))
            : Result<PostResult>.Fail(ResultCode.Rejected, "Err_KeyUsed");
    }

    private async Task<Result<PostResult>> PostOnce(int id, string? key)
    {
        using var db = factory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        // documents first: this one, locked and re-checked
        var d = await LockDocument(db, id);
        if (d is null) return Result<PostResult>.Fail(ResultCode.NotFound);
        ctx.Require(DocumentPermissions.For(d.Type));
        if (d.Status != DocumentStatus.Draft)
            return key is not null && d.IdempotencyKey == key
                ? Result<PostResult>.Ok(new PostResult(d.Id, d.Number ?? 0))
                : Result<PostResult>.Fail(ResultCode.Rejected, "Err_AlreadyPosted");
        if (key is not null && await db.Documents.AnyAsync(x => x.IdempotencyKey == key && x.Id != id))
            return Result<PostResult>.Fail(ResultCode.Rejected, "Err_KeyUsed");
        // A cashier posts only against their own cash box, whoever saved the draft.
        if (await TouchesOtherCashBox(db, d)) return Result<PostResult>.Fail(ResultCode.Rejected, "Err_OwnCashBoxOnly");
        await db.Entry(d).Collection(x => x.Lines).LoadAsync();
        await db.Entry(d).Collection(x => x.Applications).LoadAsync();

        try
        {
            // then the documents it depends on, by id
            var related = new List<int>();
            if (d.SourceDocumentId is not null) related.Add(d.SourceDocumentId.Value);
            related.AddRange(d.Applications.Select(a => a.DocumentId));
            foreach (var rid in related.Distinct().Order()) await LockDocument(db, rid, track: false);

            // A return's source may have been reversed while this posting waited for its lock: re-check under the lock.
            if (d.Type == DocumentType.PurchaseReturn && d.SourceDocumentId is null)
                throw new PostingRejected(ResultCode.Rejected, "Err_SourceRequired");
            if (d.Type is DocumentType.SaleReturn or DocumentType.PurchaseReturn && d.SourceDocumentId is int sourceId)
            {
                var sourceType = d.Type == DocumentType.SaleReturn ? DocumentType.Sale : DocumentType.Purchase;
                if (!await db.Documents.AnyAsync(x => x.Id == sourceId && x.Type == sourceType
                    && x.Status == DocumentStatus.Posted && x.AccountId == d.AccountId))
                    throw new PostingRejected(ResultCode.Rejected, "Err_SourceRequired");
            }

            if (d.Currency != Currency.IQD)
            {
                var sourceRate = d.Type is DocumentType.SaleReturn or DocumentType.PurchaseReturn && d.SourceDocumentId is int sourceDocId
                    ? await db.Documents.Where(x => x.Id == sourceDocId && x.Currency == d.Currency)
                        .Select(x => (decimal?)x.ExchangeRate).SingleOrDefaultAsync()
                    : null;
                d.ExchangeRate = sourceRate ?? await rates.RateOn(d.Date)
                    ?? throw new PostingRejected(ResultCode.Invalid, "Err_NoRate");
            }
            else d.ExchangeRate = 1;

            var products = await db.Products.AsNoTracking().Where(p => d.Lines.Select(l => l.ProductId).Contains(p.Id)).ToDictionaryAsync(p => p.Id);
            // Re-checked at posting: a product may have become a service after the draft was saved.
            if (d.Type is not (DocumentType.Sale or DocumentType.Quotation or DocumentType.SaleReturn)
                && d.Lines.FirstOrDefault(l => products[l.ProductId].Kind == ProductKind.Service) is { } service)
                throw new PostingRejected(ResultCode.Invalid, "Err_ServiceNoStock", products[service.ProductId].Name);
            await PrepareBatches(db, d, products);

            var sys = await SystemIds(db);
            var gl = new GeneralLedger(db);
            await gl.Lock(AccountKeys(d, sys));
            // With the customer's account locked: a shop that refuses sales past the credit limit refuses this one here.
            if (d.Type == DocumentType.Sale && await OverLimit(db, d) is { Refuses: true })
                throw new PostingRejected(ResultCode.Rejected, "Err_OverCreditLimit");
            var stock = new StockLedger(db);
            var damaged = await db.Warehouses.Where(w => w.SystemCode == SystemWarehouses.Damaged).Select(w => w.Id).SingleAsync();
            await stock.Lock(StockKeys(d, products, damaged));
            var issues = new Dictionary<DocumentLine, List<(int? Batch, decimal Qty)>>();
            await stock.LockBatches(await BatchKeys(db, d, products, damaged, issues));

            await ApplyPosting(db, d, gl, stock, sys, products, damaged, issues);
            if (stock.Variance != 0)
            {
                gl.Debit(sys[SystemAccounts.StockVariance], Currency.IQD, stock.Variance);
                gl.Credit(sys[SystemAccounts.Inventory], Currency.IQD, stock.Variance);
            }
            gl.Commit(d);

            d.Status = DocumentStatus.Posted;
            d.PostedAt = DateTime.Now;
            d.PostedBy = ctx.UserId;
            d.IdempotencyKey = key;
            await db.SaveChangesAsync();
            if (d.Type == DocumentType.SaleReturn && d.SourceDocumentId is int saleId)
                await RebuildPlanAfterReturn(db, saleId);

            // the number last, from the locked sequence
            d.Number = await NextNumber(db, d.Type);
            Audit(db, "Post", d.Id, null, null, $"{d.Type} #{d.Number}");
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result<PostResult>.Ok(new PostResult(d.Id, d.Number.Value));
        }
        catch (PostingRejected r)
        {
            return Result<PostResult>.Fail(r.Code, r.Detail, r.Arg);
        }
    }

    private static async Task<Document?> LockDocument(AppDbContext db, int id, bool track = true)
    {
        var q = db.Documents.FromSqlInterpolated($"SELECT * FROM Documents WITH (UPDLOCK, ROWLOCK) WHERE Id = {id}");
        return track ? await q.SingleOrDefaultAsync() : await q.AsNoTracking().SingleOrDefaultAsync();
    }

    private static async Task<long> NextNumber(AppDbContext db, DocumentType t)
    {
        var n = await db.Database.SqlQuery<long>(
            $"UPDATE Sequences SET [Next] = [Next] + 1 OUTPUT deleted.[Next] AS [Value] WHERE DocumentType = {(int)t}").ToListAsync();
        return n.Single();
    }

    private static async Task<Dictionary<string, int>> SystemIds(AppDbContext db) =>
        await db.Accounts.AsNoTracking().Where(a => a.SystemCode != null).ToDictionaryAsync(a => a.SystemCode!, a => a.Id);

    /// <summary>Every account row the posting may touch, in IQD and the document currency.</summary>
    private static IEnumerable<(int, Currency)> AccountKeys(Document d, Dictionary<string, int> sys)
    {
        var ids = new List<int>(sys.Values);
        if (d.AccountId is not null) ids.Add(d.AccountId.Value);
        if (d.CashBoxId is not null) ids.Add(d.CashBoxId.Value);
        if (d.TargetAccountId is not null) ids.Add(d.TargetAccountId.Value);
        foreach (var a in ids.Distinct())
        {
            yield return (a, Currency.IQD);
            if (d.Currency != Currency.IQD) yield return (a, d.Currency);
            if (d.UsdAmount != 0 && d.Currency != Currency.USD) yield return (a, Currency.USD);
        }
    }

    private static IEnumerable<(int, int)> StockKeys(Document d, Dictionary<int, Product> products, int damaged)
    {
        foreach (var l in d.Lines.Where(l => products[l.ProductId].Kind != ProductKind.Service))
        {
            yield return (l.ProductId, d.WarehouseId!.Value);
            if (d.TargetWarehouseId is not null) yield return (l.ProductId, d.TargetWarehouseId.Value);
            if (l.ToDamaged) yield return (l.ProductId, damaged);
        }
    }

    /// <summary>Incoming batch-tracked lines get their batch (created on first use, before any balance lock).</summary>
    private static async Task PrepareBatches(AppDbContext db, Document d, Dictionary<int, Product> products)
    {
        var saleReturn = d.Type == DocumentType.SaleReturn;
        var incoming = d.Type is DocumentType.OpeningStock or DocumentType.Purchase or DocumentType.StockIn
            || (d.Type == DocumentType.StockAdjustment);
        foreach (var l in d.Lines.Where(l => products[l.ProductId].TrackBatches && l.BatchId is null))
        {
            if (saleReturn && l.SourceLineId is int sourceLineId)
                l.BatchId = await db.StockMovements.Where(m => m.DocumentLineId == sourceLineId && m.BatchId != null && m.BaseQuantity < 0)
                    .OrderBy(m => m.Id).Select(m => m.BatchId).FirstOrDefaultAsync();
            if (l.BatchId is not null) continue;
            var isIn = saleReturn || incoming && (d.Type != DocumentType.StockAdjustment || l.BaseQuantity > 0);
            if (!isIn) continue;
            if (l.BatchNo is null) throw new PostingRejected(ResultCode.Invalid, "Err_BatchRequired", products[l.ProductId].Name);
            var b = await db.StockBatches.SingleOrDefaultAsync(x => x.ProductId == l.ProductId && x.BatchNo == l.BatchNo);
            if (b is null)
            {
                b = new StockBatch { ProductId = l.ProductId, BatchNo = l.BatchNo, ExpiryDate = l.ExpiryDate };
                db.StockBatches.Add(b);
                await db.SaveChangesAsync();
            }
            l.BatchId = b.Id;
        }
    }

    // Planned batch issues per line (FEFO), read after the product's stock row is locked. The plan is held per
    // posting call and passed along: this service is a singleton, so it must not keep posting state in a field.
    private static async Task<IEnumerable<(int, int)>> BatchKeys(AppDbContext db, Document d, Dictionary<int, Product> products, int damaged,
        Dictionary<DocumentLine, List<(int? Batch, decimal Qty)>> issues)
    {
        var keys = new List<(int, int)>();
        foreach (var l in d.Lines.Where(l => products[l.ProductId].TrackBatches))
        {
            var outgoing = d.Type is DocumentType.Sale or DocumentType.StockOut or DocumentType.Damage or DocumentType.Transfer
                || (d.Type == DocumentType.StockAdjustment && l.BaseQuantity < 0);
            if (outgoing && l.BatchId is null)
                issues[l] = await Fefo(db, l.ProductId, d.WarehouseId!.Value, Math.Abs(l.BaseQuantity), products[l.ProductId].Name);
            else issues[l] = [(l.BatchId, Math.Abs(l.BaseQuantity))];
            foreach (var (b, _) in issues[l].Where(x => x.Batch is not null))
            {
                keys.Add((b!.Value, d.WarehouseId!.Value));
                if (d.TargetWarehouseId is not null) keys.Add((b.Value, d.TargetWarehouseId.Value));
                if (l.ToDamaged) keys.Add((b.Value, damaged));
            }
        }
        return keys;
    }

    private static async Task<List<(int?, decimal)>> Fefo(AppDbContext db, int product, int warehouse, decimal qty, string name)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var available = await db.BatchBalances.Where(b => b.WarehouseId == warehouse && b.Quantity > 0)
            .Join(db.StockBatches.Where(s => s.ProductId == product && (s.ExpiryDate == null || s.ExpiryDate >= today)),
                b => b.BatchId, s => s.Id, (b, s) => new { b.BatchId, b.Quantity, s.ExpiryDate })
            .OrderBy(x => x.ExpiryDate == null).ThenBy(x => x.ExpiryDate).ThenBy(x => x.BatchId).ToListAsync();
        var result = new List<(int?, decimal)>();
        foreach (var b in available)
        {
            if (qty <= 0) break;
            var take = Math.Min(b.Quantity, qty);
            result.Add((b.BatchId, take));
            qty -= take;
        }
        if (qty > 0) throw new PostingRejected(ResultCode.Rejected, "Err_InsufficientStock", name);
        return result;
    }

    private static List<(int? Batch, decimal Qty)> Issues(Dictionary<DocumentLine, List<(int? Batch, decimal Qty)>> issues, DocumentLine l) =>
        issues.TryGetValue(l, out var list) ? list : [(l.BatchId, Math.Abs(l.BaseQuantity))];

    private async Task ApplyPosting(AppDbContext db, Document d, GeneralLedger gl, StockLedger stock, Dictionary<string, int> sys,
        Dictionary<int, Product> products, int damaged, Dictionary<DocumentLine, List<(int? Batch, decimal Qty)>> issues)
    {
        int Sys(string code) => sys[code];
        var pos = Sys(SystemAccounts.CurrencyPosition);
        var c = d.Currency;
        var rate = d.ExchangeRate;
        bool Stocked(DocumentLine l) => products[l.ProductId].Kind != ProductKind.Service;
        string Name(DocumentLine l) => products[l.ProductId].Name;
        var wh = d.WarehouseId ?? 0;

        decimal IssueAtAverage(DocumentLine l, int? toWarehouse, bool carryValue)
        {
            decimal total = 0;
            foreach (var (batch, q) in Issues(issues, l))
            {
                var v = stock.OutAtAverage(d, l, l.ProductId, wh, q, batch, Name(l));
                if (toWarehouse is not null) stock.In(d, l, l.ProductId, toWarehouse.Value, q, carryValue ? v : 0, batch);
                total += v;
            }
            l.UnitCost = l.BaseQuantity == 0 ? 0 : Calc.R(total / Math.Abs(l.BaseQuantity));
            return total;
        }

        switch (d.Type)
        {
            case DocumentType.Quotation:
                break; // numbered, no effect on stock or accounts

            case DocumentType.OpeningStock:
            case DocumentType.Purchase:
            {
                // No service lines here: refused when the draft is saved and again at posting (a bought service is an expense voucher).
                decimal value = 0;
                foreach (var l in d.Lines)
                {
                    var lineValue = Calc.R(l.NetAmount * rate);
                    l.UnitCost = l.BaseQuantity == 0 ? 0 : Calc.R(lineValue / l.BaseQuantity);
                    stock.In(d, l, l.ProductId, wh, l.BaseQuantity, lineValue, l.BatchId);
                    value += lineValue;
                }
                if (d.Type == DocumentType.OpeningStock)
                {
                    gl.Debit(Sys(SystemAccounts.Inventory), Currency.IQD, value);
                    gl.Credit(Sys(SystemAccounts.OpeningBalances), Currency.IQD, value);
                    break;
                }
                gl.Transfer(Sys(SystemAccounts.Inventory), Currency.IQD, value, d.AccountId!.Value, c, d.LinesNet, pos);
                if (d.Paid > 0) { gl.Debit(d.AccountId!.Value, c, d.Paid); gl.Credit(d.CashBoxId!.Value, c, d.Paid); }
                break;
            }
            case DocumentType.PurchaseReturn:
            {
                var src = await SourceLines(db, d);
                decimal value = 0;
                foreach (var l in d.Lines)
                {
                    var s = src[l.SourceLineId!.Value];
                    var lineValue = await ReturnValue(db, s, l.BaseQuantity, DocumentType.PurchaseReturn, Name(l));
                    await FinalReturnNet(db, s, l, DocumentType.PurchaseReturn);
                    l.UnitCost = l.BaseQuantity == 0 ? 0 : Calc.R(lineValue / l.BaseQuantity);
                    stock.OutAtValue(d, l, l.ProductId, wh, l.BaseQuantity, lineValue, s.BatchId, Name(l));
                    value += lineValue;
                }
                gl.Transfer(d.AccountId!.Value, c, d.LinesNet, Sys(SystemAccounts.Inventory), Currency.IQD, value, pos);
                if (d.Paid > 0) { gl.Debit(d.CashBoxId!.Value, c, d.Paid); gl.Credit(d.AccountId!.Value, c, d.Paid); }
                break;
            }
            case DocumentType.Sale:
            {
                if (d.AccountId == Sys(SystemAccounts.CashCustomer) && d.Paid != d.LinesNet)
                    throw new PostingRejected(ResultCode.Invalid, "Err_CashCustomerPaysAll");
                await CheckPrices(db, d, products);
                decimal cost = 0;
                foreach (var l in d.Lines)
                {
                    if (!Stocked(l)) { l.UnitCost = 0; continue; }
                    cost += IssueAtAverage(l, null, false);
                }
                gl.Debit(d.AccountId!.Value, c, d.LinesNet);
                gl.Credit(Sys(SystemAccounts.Sales), c, d.LinesNet);
                gl.Debit(Sys(SystemAccounts.CostOfSales), Currency.IQD, cost);
                gl.Credit(Sys(SystemAccounts.Inventory), Currency.IQD, cost);
                if (d.Paid > 0) { gl.Debit(d.CashBoxId!.Value, c, d.Paid); gl.Credit(d.AccountId!.Value, c, d.Paid); }
                break;
            }
            case DocumentType.SaleReturn:
            {
                if (d.SourceDocumentId is int saleId)
                {
                    await CheckPlanAllowsReturn(db, saleId);
                    // a line returned against the invoice: never more than was sold on it, less what was already returned
                    var src = await SourceLines(db, d);
                    foreach (var l in d.Lines.Where(x => x.SourceLineId is int id && src.ContainsKey(id)))
                        await CheckReturnLimit(db, src[l.SourceLineId!.Value], l.BaseQuantity, DocumentType.SaleReturn, Name(l));
                }
                var currentCosts = d.Lines.Where(Stocked).Select(l => l.ProductId).Distinct()
                    .ToDictionary(productId => productId, productId => stock.Average(productId, wh));
                decimal toStock = 0, toDamage = 0;
                foreach (var l in d.Lines)
                {
                    var lineValue = Stocked(l) ? Calc.R(currentCosts[l.ProductId] * l.BaseQuantity) : 0;
                    l.UnitCost = Stocked(l) ? currentCosts[l.ProductId] : 0;
                    if (!Stocked(l)) continue;
                    if (l.ToDamaged) { stock.In(d, l, l.ProductId, damaged, l.BaseQuantity, 0, l.BatchId); toDamage += lineValue; }
                    else { stock.In(d, l, l.ProductId, wh, l.BaseQuantity, lineValue, l.BatchId); toStock += lineValue; }
                }
                // checked after the final-return adjustment, on the exact amounts
                if (d.AccountId == Sys(SystemAccounts.CashCustomer) && d.Paid != d.LinesNet)
                    throw new PostingRejected(ResultCode.Invalid, "Err_CashCustomerPaysAll");
                gl.Debit(Sys(SystemAccounts.Sales), c, d.LinesNet);
                gl.Credit(d.AccountId!.Value, c, d.LinesNet);
                gl.Debit(Sys(SystemAccounts.Inventory), Currency.IQD, toStock);
                gl.Debit(Sys(SystemAccounts.DamageLoss), Currency.IQD, toDamage);
                gl.Credit(Sys(SystemAccounts.CostOfSales), Currency.IQD, toStock + toDamage);
                if (d.Paid > 0) { gl.Debit(d.AccountId!.Value, c, d.Paid); gl.Credit(d.CashBoxId!.Value, c, d.Paid); }
                break;
            }
            case DocumentType.StockIn:
            {
                decimal value = 0;
                foreach (var l in d.Lines)
                {
                    var unitCost = l.Price > 0 ? Calc.R(l.Price / l.Factor * rate) : stock.Average(l.ProductId, wh);
                    if (unitCost <= 0) throw new PostingRejected(ResultCode.Invalid, "Err_NoCost", Name(l));
                    var lineValue = Calc.R(l.BaseQuantity * unitCost);
                    l.UnitCost = unitCost;
                    stock.In(d, l, l.ProductId, wh, l.BaseQuantity, lineValue, l.BatchId);
                    value += lineValue;
                }
                gl.Debit(Sys(SystemAccounts.Inventory), Currency.IQD, value);
                gl.Credit(d.AccountId!.Value, Currency.IQD, value);
                break;
            }
            case DocumentType.StockOut:
            {
                var value = d.Lines.Sum(l => IssueAtAverage(l, null, false));
                gl.Debit(d.AccountId!.Value, Currency.IQD, value);
                gl.Credit(Sys(SystemAccounts.Inventory), Currency.IQD, value);
                break;
            }
            case DocumentType.Damage:
            {
                // Out of the sellable warehouse at cost, into the damaged warehouse without value.
                var value = d.Lines.Sum(l => IssueAtAverage(l, d.TargetWarehouseId, carryValue: false));
                gl.Debit(Sys(SystemAccounts.DamageLoss), Currency.IQD, value);
                gl.Credit(Sys(SystemAccounts.Inventory), Currency.IQD, value);
                break;
            }
            case DocumentType.Transfer:
                foreach (var l in d.Lines) IssueAtAverage(l, d.TargetWarehouseId, carryValue: true);
                break; // value unchanged: no entry
            case DocumentType.StockAdjustment:
            {
                decimal net = 0;
                foreach (var l in d.Lines)
                {
                    if (l.BaseQuantity > 0)
                    {
                        // Increase at the last purchase/opening cost, else the current average, else refuse (docs/01 §1).
                        var last = await db.DocumentLines.Where(x => x.ProductId == l.ProductId)
                            .Join(db.Documents.Where(x => (x.Type == DocumentType.Purchase || x.Type == DocumentType.OpeningStock)
                                && x.Status == DocumentStatus.Posted), x => x.DocumentId, x => x.Id, (x, doc) => new { x.UnitCost, x.Id })
                            .OrderByDescending(x => x.Id).Select(x => (decimal?)x.UnitCost).FirstOrDefaultAsync();
                        var unitCost = last ?? stock.Average(l.ProductId, wh);
                        if (unitCost <= 0) throw new PostingRejected(ResultCode.Invalid, "Err_NoCost", Name(l));
                        var lineValue = Calc.R(l.BaseQuantity * unitCost);
                        l.UnitCost = unitCost;
                        stock.In(d, l, l.ProductId, wh, l.BaseQuantity, lineValue, l.BatchId);
                        net += lineValue;
                    }
                    else net -= IssueAtAverage(l, null, false);
                }
                gl.Debit(Sys(SystemAccounts.Inventory), Currency.IQD, net);
                gl.Credit(Sys(SystemAccounts.StockVariance), Currency.IQD, net);
                break;
            }
            case DocumentType.Receipt:
                gl.Debit(d.CashBoxId!.Value, c, d.Amount);
                gl.Credit(d.AccountId!.Value, c, d.Amount);
                await ApplyToInvoices(db, d, DocumentType.Sale);
                break;
            case DocumentType.Payment:
                gl.Debit(d.AccountId!.Value, c, d.Amount);
                gl.Credit(d.CashBoxId!.Value, c, d.Amount);
                await ApplyToInvoices(db, d, DocumentType.Purchase);
                break;
            case DocumentType.Expense:
                gl.Debit(d.AccountId!.Value, c, d.Amount);
                gl.Credit(d.CashBoxId!.Value, c, d.Amount);
                break;
            case DocumentType.Income:
                gl.Debit(d.CashBoxId!.Value, c, d.Amount);
                gl.Credit(d.AccountId!.Value, c, d.Amount);
                break;
            case DocumentType.AccountOpening:
                gl.Debit(d.AccountId!.Value, c, d.Amount);
                gl.Credit(Sys(SystemAccounts.OpeningBalances), c, d.Amount);
                break;
            case DocumentType.AccountTransfer:
                // The receiving account is debited, the giving account credited, once per currency (zero sides are skipped).
                gl.Debit(d.TargetAccountId!.Value, Currency.IQD, d.Amount);
                gl.Credit(d.AccountId!.Value, Currency.IQD, d.Amount);
                gl.Debit(d.TargetAccountId.Value, Currency.USD, d.UsdAmount);
                gl.Credit(d.AccountId.Value, Currency.USD, d.UsdAmount);
                break;
            case DocumentType.InstallmentDiscount:
                gl.Debit(Sys(SystemAccounts.InstallmentDiscount), c, d.Amount);
                gl.Credit(d.AccountId!.Value, c, d.Amount);
                await ApplyToInvoices(db, d, DocumentType.Sale, discount: true);
                break;
        }
    }

    /// <summary>
    /// Checks every allocation against the invoice's remaining (invoices are locked) and, for an invoice with an
    /// active installment plan, always spreads it over the dues oldest first (the dues' only writer).
    /// </summary>
    private static async Task ApplyToInvoices(AppDbContext db, Document v, DocumentType invoiceType, bool discount = false)
    {
        foreach (var a in v.Applications.OrderBy(a => a.DocumentId).ToList())
        {
            var inv = await db.Documents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == a.DocumentId);
            if (inv is null || inv.Type != invoiceType || inv.Status != DocumentStatus.Posted || inv.AccountId != v.AccountId || inv.Currency != v.Currency)
                throw new PostingRejected(ResultCode.Invalid, "Err_InvoiceNotOpen");
            var remaining = (await RemainingMap(db, [inv.Id])).GetValueOrDefault(inv.Id);
            if (a.Amount > remaining) throw new PostingRejected(ResultCode.Invalid, "Err_AllocationTooLarge");

            var plan = await db.Plans.Include(p => p.Dues).SingleOrDefaultAsync(p => p.SaleDocumentId == inv.Id && !p.IsCancelled);
            if (plan is null)
            {
                if (discount) throw new PostingRejected(ResultCode.Invalid, "Err_NoPlan");
                continue;
            }
            var dues = plan.Dues.OrderBy(x => x.Seq).ToList();
            var shares = Calc.OldestFirst(dues.Select(x => x.Remaining).ToList(), a.Amount);
            db.PaymentApplications.Remove(a);
            for (var k = 0; k < dues.Count; k++)
            {
                if (shares[k] == 0) continue;
                if (discount) dues[k].Discounted += shares[k]; else dues[k].Paid += shares[k];
                db.PaymentApplications.Add(new PaymentApplication { VoucherId = v.Id, DocumentId = inv.Id, PlanDueId = dues[k].Id, Amount = shares[k] });
            }
            var rest = a.Amount - shares.Sum();
            if (rest > 0) db.PaymentApplications.Add(new PaymentApplication { VoucherId = v.Id, DocumentId = inv.Id, Amount = rest });
        }
    }

    private static async Task<Dictionary<int, DocumentLine>> SourceLines(AppDbContext db, Document d) =>
        await db.DocumentLines.AsNoTracking().Where(l => l.DocumentId == d.SourceDocumentId).ToDictionaryAsync(l => l.Id);

    /// <summary>
    /// Value of a returned quantity at the original line's cost; checks it does not exceed the original line minus
    /// posted returns (re-read under the source lock). Returning the whole remainder takes the exact remaining value.
    /// </summary>
    private static async Task<decimal> ReturnValue(AppDbContext db, DocumentLine source, decimal qty, DocumentType returnType, string name)
    {
        var prior = await db.DocumentLines.Where(l => l.SourceLineId == source.Id)
            .Join(db.Documents.Where(x => x.Type == returnType && x.Status == DocumentStatus.Posted), l => l.DocumentId, x => x.Id, (l, x) => l)
            .Select(l => new { l.BaseQuantity, Value = l.UnitCost * l.BaseQuantity }).ToListAsync();
        var returnedQty = prior.Sum(p => p.BaseQuantity);
        if (returnedQty + qty > source.BaseQuantity) throw new PostingRejected(ResultCode.Rejected, "Err_ReturnExceeds", name);
        var sourceValue = Calc.R(source.UnitCost * source.BaseQuantity);
        return returnedQty + qty == source.BaseQuantity ? sourceValue - Calc.R(prior.Sum(p => p.Value)) : Calc.R(source.UnitCost * qty);
    }

    /// <summary>The quantity already returned on an original line (posted returns) plus this one must not pass it.</summary>
    private static async Task CheckReturnLimit(AppDbContext db, DocumentLine source, decimal qty, DocumentType returnType, string name)
    {
        var returned = await db.DocumentLines.Where(l => l.SourceLineId == source.Id)
            .Join(db.Documents.Where(x => x.Type == returnType && x.Status == DocumentStatus.Posted), l => l.DocumentId, x => x.Id, (l, x) => l.BaseQuantity)
            .SumAsync(q => (decimal?)q) ?? 0;
        if (returned + qty > source.BaseQuantity) throw new PostingRejected(ResultCode.Rejected, "Err_ReturnExceeds", name);
    }

    /// <summary>
    /// The return that completes an original line takes exactly what is left of the line's net (net − previous
    /// returns), so successive partial returns leave the invoice at zero, not 0.0001.
    /// </summary>
    private static async Task FinalReturnNet(AppDbContext db, DocumentLine source, DocumentLine line, DocumentType returnType)
    {
        var prior = await db.DocumentLines.Where(l => l.SourceLineId == source.Id && l.Id != line.Id)
            .Join(db.Documents.Where(x => x.Type == returnType && x.Status == DocumentStatus.Posted), l => l.DocumentId, x => x.Id, (l, x) => l)
            .Select(l => new { l.BaseQuantity, l.NetAmount }).ToListAsync();
        if (prior.Sum(p => p.BaseQuantity) + line.BaseQuantity == source.BaseQuantity)
            line.NetAmount = source.NetAmount - prior.Sum(p => p.NetAmount);
    }

    /// <summary>
    /// A user bound to a cash box (not an administrator) may not touch any other cash box: neither as the document's
    /// cash box nor as its account (a receipt or payment whose account is a colleague's cash box moves that cash).
    /// </summary>
    private async Task<bool> TouchesOtherCashBox(AppDbContext db, Document d)
    {
        if (ctx.CashBoxId is not { } own || ctx.IsAdmin) return false;
        // docs/01 §7: a bound cashier transfers only out of their own box, to any account or box.
        if (d.Type == DocumentType.AccountTransfer) return d.AccountId != own;
        if (d.CashBoxId is not null && d.CashBoxId != own) return true;
        return d.AccountId is { } acc && acc != own
               && await db.Accounts.AnyAsync(a => a.Id == acc && a.Kind == AccountKind.CashBox);
    }

    /// <summary>docs/01 §3: a sale whose plan has paid or discounted dues cannot be returned.</summary>
    private static async Task CheckPlanAllowsReturn(AppDbContext db, int saleId)
    {
        var plan = await db.Plans.Include(p => p.Dues).SingleOrDefaultAsync(p => p.SaleDocumentId == saleId && !p.IsCancelled);
        if (plan is not null && plan.Dues.Any(x => x.Paid > 0 || x.Discounted > 0))
            throw new PostingRejected(ResultCode.Rejected, "Err_PlanHasPayments");
    }

    /// <summary>After a return on a sale with an unpaid plan: cancel it and rebuild it from the new remaining with
    /// the same count and first due date (docs/01 §3).</summary>
    private static async Task RebuildPlanAfterReturn(AppDbContext db, int saleId)
    {
        var plan = await db.Plans.Include(p => p.Dues).SingleOrDefaultAsync(p => p.SaleDocumentId == saleId && !p.IsCancelled);
        if (plan is null) return;
        plan.IsCancelled = true;
        await db.SaveChangesAsync();
        var remaining = (await RemainingMap(db, [saleId])).GetValueOrDefault(saleId);
        if (remaining <= 0) return;
        var rebuilt = new Plan
        {
            SaleDocumentId = saleId, AccountId = plan.AccountId, GuarantorName = plan.GuarantorName, GuarantorPhone = plan.GuarantorPhone,
            GuarantorAddress = plan.GuarantorAddress, DownPayment = plan.DownPayment, DownPaymentVoucherId = plan.DownPaymentVoucherId,
            Total = remaining, Count = plan.Count, FirstDueDate = plan.FirstDueDate,
        };
        var currency = await db.Documents.Where(x => x.Id == saleId).Select(x => x.Currency).SingleAsync();
        foreach (var (seq, due, amount) in Calc.Schedule(remaining, plan.Count, plan.FirstDueDate, Calc.InstallmentStep(currency)))
            rebuilt.Dues.Add(new PlanDue { Seq = seq, DueDate = due, Amount = amount });
        db.Plans.Add(rebuilt);
        await db.SaveChangesAsync();
    }

    /// <summary>Sales only: a price different from the packaging's listed price for the level and currency requires
    /// Price.Edit; the change is audited inside the posting transaction.</summary>
    private async Task CheckPrices(AppDbContext db, Document d, Dictionary<int, Product> products)
    {
        var level = d.PriceLevel ?? PriceLevel.Retail;
        foreach (var l in d.Lines)
        {
            var listed = await db.ProductPrices.Where(p => p.ProductUnitId == l.UnitId && p.PriceKind == ProductPriceKind.Sale
                    && p.PriceLevel == level && p.Currency == d.Currency)
                .Select(p => (decimal?)p.Value).SingleOrDefaultAsync();
            if (listed is null || listed == l.Price) continue;
            if (!ctx.Has(Permissions.PriceEdit)) throw new PostingRejected(ResultCode.Rejected, "Err_PriceEditDenied", products[l.ProductId].Name);
            Audit(db, "PriceChange", d.Id, products[l.ProductId].Name, listed.Value.ToString(CultureInfo.InvariantCulture),
                l.Price.ToString(CultureInfo.InvariantCulture));
        }
    }

    // ── reversal ─────────────────────────────────────────────────

    /// <summary>Reverses a posted document with a linked document dated today: opposite movements at the same values
    /// and the opposite entry. Refused while posted documents depend on it. Needs Posting.Cancel and a reason.</summary>
    [Requires(Permissions.PostingCancel)]
    public async Task<Result<PostResult>> Reverse(int id, string reason, string? key = null)
    {
        ctx.Require(Permissions.PostingCancel);
        if (string.IsNullOrWhiteSpace(reason)) return Result<PostResult>.Fail(ResultCode.Invalid, "Err_ReasonRequired");
        for (var attempt = 1; ; attempt++)
        {
            try { return await ReverseOnce(id, reason.Trim(), key); }
            catch (Exception ex) when (SqlErrors.IsDeadlock(ex) && attempt <= 3) { await Task.Delay(25 * attempt + Random.Shared.Next(25)); }
            catch (Exception ex) when (SqlErrors.IsDeadlock(ex) || ex is DbUpdateConcurrencyException) { return Result<PostResult>.Fail(ResultCode.Conflict, "Err_TryAgain"); }
            catch (Exception ex) when (SqlErrors.IsUnique(ex) && key is not null) { return Result<PostResult>.Fail(ResultCode.Rejected, "Err_KeyUsed"); }
        }
    }

    private async Task<Result<PostResult>> ReverseOnce(int id, string reason, string? key)
    {
        using var db = factory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var d = await LockDocument(db, id);
        if (d is null) return Result<PostResult>.Fail(ResultCode.NotFound);
        if (d.Status != DocumentStatus.Posted || d.ReversalOfId is not null) return Result<PostResult>.Fail(ResultCode.Rejected, "Err_NotReversible");
        if (d.Type == DocumentType.Quotation) return Result<PostResult>.Fail(ResultCode.Rejected, "Err_NotReversible");
        if (await TouchesOtherCashBox(db, d)) return Result<PostResult>.Fail(ResultCode.Rejected, "Err_OwnCashBoxOnly");

        // Posted documents that depend on this one must be reversed first.
        var dependants = await db.Documents.AnyAsync(x => x.SourceDocumentId == d.Id && x.Status == DocumentStatus.Posted && x.Type != DocumentType.Sale)
            || await db.PaymentApplications.Where(a => a.DocumentId == d.Id)
                .Join(db.Documents.Where(v => v.Status == DocumentStatus.Posted), a => a.VoucherId, v => v.Id, (a, v) => a).AnyAsync()
            || await db.Plans.AnyAsync(p => p.SaleDocumentId == d.Id && !p.IsCancelled && p.Dues.Any(x => x.Paid > 0 || x.Discounted > 0));
        if (dependants) return Result<PostResult>.Fail(ResultCode.Rejected, "Err_HasDependants");

        // Lock what this document wrote into (the invoices a voucher paid, a return's sale), in id order like Post,
        // so a concurrent posting cannot change the same installment dues or returned quantities.
        var touched = await db.PaymentApplications.Where(a => a.VoucherId == d.Id).Select(a => a.DocumentId).ToListAsync();
        if (d.SourceDocumentId is not null) touched.Add(d.SourceDocumentId.Value);
        foreach (var rid in touched.Distinct().Order()) await LockDocument(db, rid, track: false);
        // Undoing a return on a sale whose plan already has payments would leave the plan below the debt.
        if (d.Type == DocumentType.SaleReturn
            && await db.Plans.AnyAsync(p => p.SaleDocumentId == d.SourceDocumentId && !p.IsCancelled && p.Dues.Any(x => x.Paid > 0 || x.Discounted > 0)))
            return Result<PostResult>.Fail(ResultCode.Rejected, "Err_PlanHasPayments");

        var rev = new Document
        {
            Type = d.Type, Status = DocumentStatus.Posted, Date = DateOnly.FromDateTime(DateTime.Today), AccountId = d.AccountId,
            CustomerName = d.CustomerName, CustomerPhone = d.CustomerPhone, CustomerAddress = d.CustomerAddress,
            WarehouseId = d.WarehouseId, TargetWarehouseId = d.TargetWarehouseId, CashBoxId = d.CashBoxId, Currency = d.Currency,
            ExchangeRate = d.ExchangeRate, Amount = d.Amount, TargetAccountId = d.TargetAccountId, UsdAmount = d.UsdAmount, ReversalOfId = d.Id, Reason = reason, IdempotencyKey = key,
            CreatedBy = ctx.UserId, PostedBy = ctx.UserId, PostedAt = DateTime.Now,
        };
        db.Documents.Add(rev);
        await db.SaveChangesAsync();

        var moves = await db.StockMovements.AsNoTracking().Where(m => m.DocumentId == d.Id).OrderBy(m => m.Id).ToListAsync();
        var entries = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).Where(e => e.DocumentId == d.Id).ToListAsync();
        var names = await db.Products.AsNoTracking().Where(p => moves.Select(m => m.ProductId).Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);

        try
        {
            var sys = await SystemIds(db);
            var gl = new GeneralLedger(db);
            await gl.Lock(entries.SelectMany(e => e.Lines).Select(l => (l.AccountId, l.Currency))
                .Append((sys[SystemAccounts.StockVariance], Currency.IQD)).Append((sys[SystemAccounts.Inventory], Currency.IQD)));
            var stock = new StockLedger(db);
            await stock.Lock(moves.Select(m => (m.ProductId, m.WarehouseId)));
            await stock.LockBatches(moves.Where(m => m.BatchId is not null).Select(m => (m.BatchId!.Value, m.WarehouseId)));

            // Undo the latest movement first, so a transfer's "in" is taken back before its "out" is restored.
            foreach (var m in moves.OrderByDescending(m => m.Id))
            {
                if (m.BaseQuantity > 0) stock.OutAtValue(rev, null, m.ProductId, m.WarehouseId, m.BaseQuantity, m.Value, m.BatchId, names[m.ProductId], m.Id);
                else stock.In(rev, null, m.ProductId, m.WarehouseId, -m.BaseQuantity, -m.Value, m.BatchId, m.Id);
            }
            foreach (var e in entries)
            {
                foreach (var l in e.Lines) { gl.Debit(l.AccountId, l.Currency, l.Credit); gl.Credit(l.AccountId, l.Currency, l.Debit); }
                gl.Commit(rev, e.Id);
            }
            if (stock.Variance != 0)
            {
                gl.Debit(sys[SystemAccounts.StockVariance], Currency.IQD, stock.Variance);
                gl.Credit(sys[SystemAccounts.Inventory], Currency.IQD, stock.Variance);
                gl.Commit(rev);
            }

            // A reversed voucher no longer pays (or discounts) its installment dues.
            foreach (var a in await db.PaymentApplications.Where(a => a.VoucherId == d.Id && a.PlanDueId != null).ToListAsync())
            {
                var due = await db.PlanDues.SingleAsync(x => x.Id == a.PlanDueId);
                if (d.Type == DocumentType.InstallmentDiscount) due.Discounted -= a.Amount; else due.Paid -= a.Amount;
            }
            // A reversed sale cancels its (unpaid) plan.
            foreach (var p in await db.Plans.Where(p => p.SaleDocumentId == d.Id && !p.IsCancelled).ToListAsync()) p.IsCancelled = true;

            d.Status = DocumentStatus.Reversed;
            if (d.Type == DocumentType.SaleReturn && d.SourceDocumentId is int saleId)
            {
                // The sale's remaining grew back: an unpaid plan is rebuilt from it, as after the return itself.
                await db.SaveChangesAsync();
                await RebuildPlanAfterReturn(db, saleId);
            }
            rev.Number = await NextNumber(db, d.Type);
            Audit(db, "Reverse", d.Id, reason, $"{d.Type} #{d.Number}", $"#{rev.Number}");
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result<PostResult>.Ok(new PostResult(rev.Id, rev.Number!.Value));
        }
        catch (PostingRejected r)
        {
            return Result<PostResult>.Fail(r.Code, r.Detail, r.Arg);
        }
    }

    // ── last price ───────────────────────────────────────────────

    /// <summary>
    /// What the customer last paid for this packaging (a sale) or what the supplier last charged (a purchase), from the
    /// newest posted invoice of that type that is not reversed. Null when there is none, and for the cash customer, whose
    /// invoices belong to many people.
    /// </summary>
    [RequiresAny(Permissions.SalesPost, Permissions.PurchasesPost)]
    public async Task<LastPrice?> LastPrice(int accountId, int productId, int unitId, DocumentType type)
    {
        ctx.RequireAny(Permissions.SalesPost, Permissions.PurchasesPost);
        if (type is not (DocumentType.Sale or DocumentType.Purchase)) return null;
        using var db = factory.Create();
        if (await db.Accounts.AnyAsync(a => a.Id == accountId && a.SystemCode == SystemAccounts.CashCustomer)) return null;
        return await (from l in db.DocumentLines
                      join d in db.Documents on l.DocumentId equals d.Id
                      where d.AccountId == accountId && d.Type == type && d.Status == DocumentStatus.Posted && d.ReversalOfId == null
                            && l.ProductId == productId && l.UnitId == unitId
                      orderby d.Date descending, d.Id descending, l.Id descending
                      select new LastPrice(l.Price, l.LineDiscount, d.Currency, d.Date, d.Number)).FirstOrDefaultAsync();
    }

    // ── credit limit ─────────────────────────────────────────────

    /// <summary>
    /// What a customer would owe, in dinars, once a sale draft is posted, when it leaves part unpaid and that crosses the
    /// customer's credit limit (dollars at the rate of the document's date; without a rate they are left out). Null when the
    /// customer has no limit, the sale is paid in full, or the limit holds. Whether it only warns or refuses is the shop's
    /// setting (<see cref="StoreProfile.RefuseOverCreditLimit"/>); posting checks it again under its locks.
    /// </summary>
    [Requires(Permissions.SalesPost)]
    public async Task<CreditWarning?> CreditCheck(int draftId)
    {
        ctx.Require(Permissions.SalesPost);
        using var db = factory.Create();
        var d = await db.Documents.AsNoTracking().Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == draftId);
        if (d is null || d.Type != DocumentType.Sale || d.Status != DocumentStatus.Draft || d.AccountId is null) return null;
        return await OverLimit(db, d);
    }

    private async Task<CreditWarning?> OverLimit(AppDbContext db, Document d)
    {
        if (d.Type != DocumentType.Sale || d.AccountId is null) return null;
        var limit = await db.Accounts.Where(a => a.Id == d.AccountId && a.Kind == AccountKind.Customer)
            .Select(a => a.CreditLimit).SingleOrDefaultAsync();
        var unpaid = d.LinesNet - d.Paid;
        if (limit is null || unpaid <= 0) return null;
        var rate = await rates.RateOn(d.Date) ?? 0;
        decimal Iqd(Currency c, decimal v) => c == Currency.USD ? v * rate : v;
        var owed = (await db.AccountBalances.AsNoTracking().Where(b => b.AccountId == d.AccountId).ToListAsync())
            .Sum(b => Iqd(b.Currency, b.Balance));
        var after = owed + Iqd(d.Currency, unpaid);
        if (after <= limit) return null;
        var refuses = await db.StoreProfiles.AsNoTracking().Select(s => s.RefuseOverCreditLimit).FirstOrDefaultAsync();
        return new CreditWarning(limit.Value, Math.Round(owed, 0), Math.Round(after, 0), refuses);
    }

    // ── quotations ───────────────────────────────────────────────

    /// <summary>Turns a posted quotation into a sale draft linked to it; converting again returns that same sale
    /// while it is not reversed.</summary>
    [Requires(Permissions.SalesPost)]
    public async Task<Result<int>> ConvertQuotation(int quotationId)
    {
        ctx.Require(Permissions.SalesPost);
        using var db = factory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var q = await LockDocument(db, quotationId);
        if (q is null || q.Type != DocumentType.Quotation) return Result<int>.Fail(ResultCode.NotFound);
        if (q.Status != DocumentStatus.Posted) return Result<int>.Fail(ResultCode.Rejected, "Err_QuotationNotPosted");
        var existing = await db.Documents.Where(x => x.SourceDocumentId == q.Id && x.Type == DocumentType.Sale && x.Status != DocumentStatus.Reversed)
            .Select(x => x.Id).FirstOrDefaultAsync();
        if (existing != 0) return Result<int>.Ok(existing);
        await db.Entry(q).Collection(x => x.Lines).LoadAsync();
        var sale = new Document
        {
            Type = DocumentType.Sale, Date = DateOnly.FromDateTime(DateTime.Today), AccountId = q.AccountId, WarehouseId = q.WarehouseId,
            CustomerName = q.CustomerName, CustomerPhone = q.CustomerPhone, CustomerAddress = q.CustomerAddress,
            Currency = q.Currency, PriceLevel = q.PriceLevel, HeaderDiscount = q.HeaderDiscount, SourceDocumentId = q.Id, CreatedBy = ctx.UserId,
            Lines = q.Lines.Select(l => new DocumentLine
            {
                ProductId = l.ProductId, UnitId = l.UnitId, Factor = l.Factor, Quantity = l.Quantity, BaseQuantity = l.BaseQuantity,
                Price = l.Price, LineDiscount = l.LineDiscount, NetAmount = l.NetAmount,
            }).ToList(),
        };
        db.Documents.Add(sale);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Result<int>.Ok(sale.Id);
    }

    private void Audit(AppDbContext db, string action, int? documentId, string? reason, string? before, string? after) =>
        db.AuditLog.Add(new AuditEntry
        {
            UserId = ctx.UserId, At = DateTime.Now, Action = action, DocumentId = documentId, Reason = reason, Before = before, After = after,
        });
}
