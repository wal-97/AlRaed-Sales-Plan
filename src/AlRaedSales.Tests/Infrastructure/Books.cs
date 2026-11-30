using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Infrastructure;

/// <summary>Posting scenarios on a throw-away database, with the books checked after every step (docs/05 §2).</summary>
public abstract class BooksTest : DbTest
{
    protected DocumentService Docs => Svc<DocumentService>();
    protected int MainWh, DamagedWh, CashBox, Customer, Supplier, CashCustomer, ExpenseAcc;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SignInAsAdmin();
        await using var db = Factory.Create();
        MainWh = await db.Warehouses.Where(w => w.SystemCode == SystemWarehouses.Main).Select(w => w.Id).SingleAsync();
        DamagedWh = await db.Warehouses.Where(w => w.SystemCode == SystemWarehouses.Damaged).Select(w => w.Id).SingleAsync();
        CashCustomer = await db.Accounts.Where(a => a.SystemCode == SystemAccounts.CashCustomer).Select(a => a.Id).SingleAsync();
        var acc = Svc<AccountDataServices>();
        CashBox = (await acc.Save(new Account { Name = "Main cash", Kind = AccountKind.CashBox })).Value;
        Customer = (await acc.Save(new Account { Name = "Customer A", Kind = AccountKind.Customer, Phone = "07700000000" })).Value;
        Supplier = (await acc.Save(new Account { Name = "Supplier S", Kind = AccountKind.Supplier })).Value;
        ExpenseAcc = (await acc.Save(new Account { Name = "Rent", Kind = AccountKind.Expense })).Value;
    }

    /// <summary>Creates a product; returns (productId, baseUnitId, cartonUnitId or 0).</summary>
    protected async Task<(int Product, int Unit, int Carton)> Product(string name, decimal retail = 0, decimal cartonFactor = 0,
        bool batches = false, string? cartonBarcode = null)
    {
        var p = new Product
        {
            Name = name, TrackBatches = batches,
            Units = [new ProductUnit { Name = "piece", Factor = 1, IsBase = true,
                Prices = retail > 0 ? [new ProductPrice { PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = retail }] : [] }],
        };
        if (cartonFactor > 0) p.Units.Add(new ProductUnit { Name = "carton", Factor = cartonFactor, Barcode = cartonBarcode });
        var id = (await Svc<ProductDataServices>().Save(p)).Value;
        var card = (await Svc<ProductDataServices>().Get(id))!;
        return (id, card.Units.Single(u => u.IsBase).Id, card.Units.FirstOrDefault(u => !u.IsBase)?.Id ?? 0);
    }

    protected static DocumentLine Line(int product, int unit, decimal qty, decimal price = 0, decimal discount = 0) =>
        new() { ProductId = product, UnitId = unit, Quantity = qty, Price = price, LineDiscount = discount };

    /// <summary>Saves a draft and posts it; asserts success and checks the books.</summary>
    protected async Task<int> Posted(Document d, string? key = null)
    {
        var saved = await Docs.SaveDraft(d);
        Assert.True(saved.IsOk, $"save {d.Type}: {saved}");
        var posted = await Docs.Post(saved.Value, key);
        Assert.True(posted.IsOk, $"post {d.Type}: {posted}");
        await AssertBooks();
        return saved.Value;
    }

    protected async Task<decimal> Balance(int account, Currency c = Currency.IQD)
    {
        await using var db = Factory.Create();
        return await db.AccountBalances.Where(b => b.AccountId == account && b.Currency == c).Select(b => (decimal?)b.Balance).SingleOrDefaultAsync() ?? 0;
    }

    protected async Task<decimal> SysBalance(string code, Currency c = Currency.IQD)
    {
        await using var db = Factory.Create();
        var id = await db.Accounts.Where(a => a.SystemCode == code).Select(a => a.Id).SingleAsync();
        return await Balance(id, c);
    }

    protected async Task<(decimal Qty, decimal Value)> Stock(int product, int? warehouse = null)
    {
        await using var db = Factory.Create();
        var rows = await db.StockBalances.Where(b => b.ProductId == product && (warehouse == null || b.WarehouseId == (warehouse ?? MainWh))).ToListAsync();
        return (rows.Sum(r => r.Quantity), rows.Sum(r => r.Value));
    }

    /// <summary>docs/05 §2: the five book checks, plus batch and installment consistency.</summary>
    protected async Task AssertBooks()
    {
        await using var db = Factory.Create();
        // 1. trial balance zero per currency
        foreach (var g in await db.JournalLines.GroupBy(l => l.Currency).Select(g => new { g.Key, D = g.Sum(l => l.Debit), C = g.Sum(l => l.Credit) }).ToListAsync())
            Assert.True(g.D == g.C, $"trial balance {g.Key}: {g.D} vs {g.C}");
        // every entry balances per currency
        var unbalanced = await db.JournalLines.GroupBy(l => new { l.EntryId, l.Currency })
            .Where(g => g.Sum(l => l.Debit) != g.Sum(l => l.Credit)).CountAsync();
        Assert.Equal(0, unbalanced);
        // 2. each account balance = its lines
        var sums = await db.JournalLines.GroupBy(l => new { l.AccountId, l.Currency })
            .Select(g => new { g.Key.AccountId, g.Key.Currency, B = g.Sum(l => l.Debit - l.Credit) }).ToListAsync();
        foreach (var b in await db.AccountBalances.ToListAsync())
            Assert.True(b.Balance == (sums.FirstOrDefault(s => s.AccountId == b.AccountId && s.Currency == b.Currency)?.B ?? 0),
                $"account {b.AccountId}/{b.Currency}");
        // 3. each stock balance = its movements (quantity and value)
        var moves = await db.StockMovements.GroupBy(m => new { m.ProductId, m.WarehouseId })
            .Select(g => new { g.Key.ProductId, g.Key.WarehouseId, Q = g.Sum(m => m.BaseQuantity), V = g.Sum(m => m.Value) }).ToListAsync();
        var balances = await db.StockBalances.ToListAsync();
        foreach (var s in balances)
        {
            var m = moves.FirstOrDefault(x => x.ProductId == s.ProductId && x.WarehouseId == s.WarehouseId);
            Assert.True(s.Quantity == (m?.Q ?? 0), $"stock qty {s.ProductId}/{s.WarehouseId}");
            Assert.True(s.Value == (m?.V ?? 0), $"stock value {s.ProductId}/{s.WarehouseId}: {s.Value} vs {m?.V}");
            Assert.True(s.Quantity >= 0);
        }
        // 4. inventory account = Σ value on hand (exact; variance written off moves through the same account)
        var inventory = await db.Accounts.Where(a => a.SystemCode == SystemAccounts.Inventory).Select(a => a.Id).SingleAsync();
        var invBalance = await db.AccountBalances.Where(b => b.AccountId == inventory && b.Currency == Currency.IQD).Select(b => (decimal?)b.Balance).SingleOrDefaultAsync() ?? 0;
        Assert.Equal(balances.Sum(b => b.Value), invBalance);
        // 5. batch balances = their product's balance for tracked products
        var tracked = await db.Products.Where(p => p.TrackBatches).Select(p => p.Id).ToListAsync();
        foreach (var s in balances.Where(b => tracked.Contains(b.ProductId)))
        {
            var batchSum = await db.BatchBalances.Where(b => b.WarehouseId == s.WarehouseId)
                .Join(db.StockBatches.Where(x => x.ProductId == s.ProductId), b => b.BatchId, x => x.Id, (b, x) => b.Quantity).SumAsync(q => (decimal?)q) ?? 0;
            Assert.Equal(s.Quantity, batchSum);
        }
        // 6b. each active plan's remaining dues equal its invoice's remaining
        foreach (var plan in await db.Plans.Include(p => p.Dues).Where(p => !p.IsCancelled).ToListAsync())
        {
            var invoice = (await Svc<DocumentService>().List(DocumentType.Sale, take: 5000)).Single(r => r.Id == plan.SaleDocumentId);
            Assert.Equal(invoice.Remaining, plan.Dues.Sum(x => x.Amount - x.Paid - x.Discounted));
        }
        // 6. installment dues: Paid/Discounted = allocations of posted vouchers
        foreach (var due in await db.PlanDues.ToListAsync())
        {
            var apps = await db.PaymentApplications.Where(a => a.PlanDueId == due.Id)
                .Join(db.Documents.Where(v => v.Status == DocumentStatus.Posted), a => a.VoucherId, v => v.Id, (a, v) => new { a.Amount, v.Type }).ToListAsync();
            Assert.Equal(apps.Where(a => a.Type != DocumentType.InstallmentDiscount).Sum(a => a.Amount), due.Paid);
            Assert.Equal(apps.Where(a => a.Type == DocumentType.InstallmentDiscount).Sum(a => a.Amount), due.Discounted);
        }
    }
}
