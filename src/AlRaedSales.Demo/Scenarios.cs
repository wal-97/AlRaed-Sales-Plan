using Domain.Models;
using EntityDB.ServicesFolder.Posting;
using Utility;

namespace AlRaedSales.Demo;

/// <summary>
/// The acceptance scenarios on the demo data, each printed with the numbers before and after and checked: a wrong
/// number stops the run. They can be run again: every check compares the change, not the totals.
/// </summary>
public sealed partial class DemoTool
{
    private int _step;

    private void Title(string text) => Console.WriteLine($"{Environment.NewLine}== {++_step}. {text}");
    private static void Show(string label, object value) => Console.WriteLine($"   {label,-34} {value}");
    private static string N(decimal v) => v.ToString("#,0.####");

    private static void Expect(bool ok, string what)
    {
        Console.WriteLine($"   {(ok ? "OK  " : "FAIL")} {what}");
        if (!ok) throw new DemoException("scenario check failed: " + what);
    }

    /// <summary>Pieces as packages: 675 pieces of a 20-piece carton and an 80-piece dozen read "8 x 80 + 1 x 20 + 15 x 1".</summary>
    private static string Packages(decimal pieces, IEnumerable<DemoUnit> units)
    {
        var parts = new List<string>();
        foreach (var u in units.OrderByDescending(u => u.Factor))
        {
            var n = Math.Floor(pieces / u.Factor);
            pieces -= n * u.Factor;
            parts.Add($"{N(n)} x {N(u.Factor)}");
        }
        return string.Join(" + ", parts);
    }

    public async Task Scenarios()
    {
        await Open(create: false);
        var (tea, _, teaUnits) = await ProductUnits(_data.Products[0].Name);
        var (pepsi, _, pepsiUnits) = await ProductUnits(_data.Products[1].Name);
        var pepsiDef = _data.Products[1].Units;
        var main = await MainWarehouse();
        var box = await AccountId(_data.CashBox);
        var ali = await AccountId(_data.Customers[0].Name);
        var supplier = await AccountId(_data.Suppliers[0].Name);
        var cashCustomer = await SystemAccount(SystemAccounts.CashCustomer);
        var docs = Svc<DocumentService>();

        // 1. A packaged product: one dozen, two cartons and five pieces, each at its own price.
        Title("Packaged product: 1 dozen (80) + 2 cartons (20) + 5 pieces, each unit at its own price, cash");
        var s0 = await Stock(pepsi);
        var box0 = await Balance(box);
        var sale1 = await Post(new Document
        {
            Type = DocumentType.Sale, AccountId = cashCustomer, WarehouseId = main, CashBoxId = box, PriceLevel = PriceLevel.Retail,
            Lines =
            [
                new() { ProductId = pepsi, UnitId = pepsiUnits[80], Quantity = 1, Price = 34_000 },
                new() { ProductId = pepsi, UnitId = pepsiUnits[20], Quantity = 2, Price = 9_000 },
                new() { ProductId = pepsi, UnitId = pepsiUnits[1], Quantity = 5, Price = 500 },
            ],
            Paid = 54_500,
        });
        var s1 = await Stock(pepsi);
        Show("invoice", $"#{sale1.Number}: 34,000 + 18,000 + 2,500 = {N(sale1.LinesNet)}");
        Show("stock in pieces", $"{N(s0.Qty)} -> {N(s1.Qty)}  ({Packages(s1.Qty, pepsiDef)})");
        Show("cash box", $"{N(box0)} -> {N(await Balance(box))}");
        Expect(sale1.LinesNet == 54_500 && s0.Qty - s1.Qty == 125, "net 54,500 and 80 + 40 + 5 = 125 pieces out");
        await CheckBooks();

        // 2. A purchase with a 10% invoice discount and part paid.
        Title("Purchase: 5 cartons at 7,500, 10% invoice discount, 10,000 paid");
        s0 = await Stock(pepsi);
        var sup0 = await Balance(supplier);
        var purchase = await Post(new Document
        {
            Type = DocumentType.Purchase, AccountId = supplier, WarehouseId = main, CashBoxId = box,
            Lines = [new() { ProductId = pepsi, UnitId = pepsiUnits[20], Quantity = 5, Price = 7_500 }],
            HeaderDiscount = 37_500 * 10 / 100m, Paid = 10_000,
        });
        s1 = await Stock(pepsi);
        var sup1 = await Balance(supplier);
        Show("invoice", $"#{purchase.Number}: 37,500 - 3,750 (10%) = {N(purchase.LinesNet)}, paid 10,000");
        Show("stock in pieces", $"{N(s0.Qty)} -> {N(s1.Qty)}");
        Show("stock value", $"{N(s0.Value)} -> {N(s1.Value)}");
        Show("supplier balance (negative = we owe)", $"{N(sup0)} -> {N(sup1)}");
        Expect(purchase.LinesNet == 33_750 && s1.Qty - s0.Qty == 100 && s1.Value - s0.Value == 33_750 && sup0 - sup1 == 23_750,
            "net 33,750; +100 pieces valued at the discounted 33,750; supplier owed 23,750 more");
        await CheckBooks();

        // 3a. A cash sale with a fixed discount.
        Title("Cash sale: 3 tea at 4,000 with a fixed 1,000 discount, paid in full");
        var t0 = await Stock(tea);
        box0 = await Balance(box);
        var cash = await Post(new Document
        {
            Type = DocumentType.Sale, AccountId = cashCustomer, WarehouseId = main, CashBoxId = box, PriceLevel = PriceLevel.Retail,
            Lines = [new() { ProductId = tea, UnitId = teaUnits[1], Quantity = 3, Price = 4_000 }], HeaderDiscount = 1_000, Paid = 11_000,
        });
        var t1 = await Stock(tea);
        var box1 = await Balance(box);
        Show("invoice", $"#{cash.Number}: 12,000 - 1,000 = {N(cash.LinesNet)}");
        Show("tea stock", $"{N(t0.Qty)} -> {N(t1.Qty)}");
        Show("cash box", $"{N(box0)} -> {N(box1)}");
        Expect(cash.LinesNet == 11_000 && t0.Qty - t1.Qty == 3 && box1 - box0 == 11_000, "net 11,000, 3 out, 11,000 into the box");
        await CheckBooks();

        // 3b. A registered customer, 5% discount, part paid.
        Title("Customer sale: 10 tea at 4,000 to a registered customer, 5% discount, 15,000 paid");
        t0 = t1;
        var ali0 = await Balance(ali);
        var credit = await Post(new Document
        {
            Type = DocumentType.Sale, AccountId = ali, WarehouseId = main, CashBoxId = box, PriceLevel = PriceLevel.Retail,
            Lines = [new() { ProductId = tea, UnitId = teaUnits[1], Quantity = 10, Price = 4_000 }], HeaderDiscount = 40_000 * 5 / 100m, Paid = 15_000,
        });
        t1 = await Stock(tea);
        var ali1 = await Balance(ali);
        Show("invoice", $"#{credit.Number}: 40,000 - 2,000 (5%) = {N(credit.LinesNet)}, paid 15,000");
        Show("tea stock", $"{N(t0.Qty)} -> {N(t1.Qty)}");
        Show("customer balance (positive = owes us)", $"{N(ali0)} -> {N(ali1)}");
        Expect(credit.LinesNet == 38_000 && t0.Qty - t1.Qty == 10 && ali1 - ali0 == 23_000, "net 38,000, 10 out, customer owes 23,000 more");
        await CheckBooks();

        // 4. A line added, then removed before posting.
        Title("Draft: two lines saved, one removed, then posted");
        t0 = t1;
        var p0 = await Stock(pepsi);
        var draft = new Document
        {
            Type = DocumentType.Sale, AccountId = cashCustomer, WarehouseId = main, CashBoxId = box, PriceLevel = PriceLevel.Retail, Paid = 8_000,
            Lines =
            [
                new() { ProductId = tea, UnitId = teaUnits[1], Quantity = 2, Price = 4_000 },
                new() { ProductId = pepsi, UnitId = pepsiUnits[20], Quantity = 1, Price = 9_000 },
            ],
        };
        var id = Ok(await docs.SaveDraft(draft), "draft");
        var saved = (await docs.Get(id))!;
        Show("draft lines", saved.Lines.Count);
        saved.Lines.RemoveAll(l => l.ProductId == pepsi);
        Ok(await docs.SaveDraft(new Document
        {
            Id = id, Type = DocumentType.Sale, AccountId = cashCustomer, WarehouseId = main, CashBoxId = box, PriceLevel = PriceLevel.Retail, Paid = 8_000,
            Lines = saved.Lines.Select(l => new DocumentLine { ProductId = l.ProductId, UnitId = l.UnitId, Quantity = l.Quantity, Price = l.Price }).ToList(),
        }), "draft without the removed line");
        var posted = await docs.Post(id, Guid.NewGuid().ToString("N"));
        if (!posted.IsOk) throw new DemoException("post draft: " + posted.Detail);
        var after = (await docs.Get(id))!;
        t1 = await Stock(tea);
        var p1 = await Stock(pepsi);
        Show("posted lines", $"{after.Lines.Count}, net {N(after.LinesNet)}");
        Show("tea / pepsi stock", $"{N(t0.Qty)} -> {N(t1.Qty)} / {N(p0.Qty)} -> {N(p1.Qty)}");
        Expect(saved.Lines.Count == 1 && after.Lines.Count == 1 && after.LinesNet == 8_000 && t0.Qty - t1.Qty == 2 && p1.Qty == p0.Qty,
            "only the kept line was posted: 2 tea out, pepsi untouched");
        await CheckBooks();

        // 5. A sale return and a purchase return.
        Title("Returns: 2 tea back from the customer sale, 1 carton back to the supplier");
        t0 = t1;
        ali0 = await Balance(ali);
        var saleLine = credit.Lines.Single();
        var saleReturn = await Post(new Document
        {
            Type = DocumentType.SaleReturn, AccountId = ali, WarehouseId = main, SourceDocumentId = credit.Id,
            Lines = [new() { ProductId = tea, UnitId = saleLine.UnitId, Quantity = 2, Price = 3_800, SourceLineId = saleLine.Id }],
        });
        t1 = await Stock(tea);
        ali1 = await Balance(ali);
        Show("sale return", $"#{saleReturn.Number}: 2 x 3,800 (price after the 5%) = {N(saleReturn.LinesNet)}");
        Show("tea stock", $"{N(t0.Qty)} -> {N(t1.Qty)}");
        Show("customer balance", $"{N(ali0)} -> {N(ali1)}");
        Expect(saleReturn.LinesNet == 7_600 && t1.Qty - t0.Qty == 2 && ali0 - ali1 == 7_600, "2 back in stock, customer owes 7,600 less");

        p0 = await Stock(pepsi);
        sup0 = await Balance(supplier);
        var purchaseLine = purchase.Lines.Single();
        var purchaseReturn = await Post(new Document
        {
            Type = DocumentType.PurchaseReturn, AccountId = supplier, WarehouseId = main, SourceDocumentId = purchase.Id,
            Lines = [new() { ProductId = pepsi, UnitId = purchaseLine.UnitId, Quantity = 1, SourceLineId = purchaseLine.Id }],
        });
        p1 = await Stock(pepsi);
        sup1 = await Balance(supplier);
        Show("purchase return", $"#{purchaseReturn.Number}: 1 carton at {N(purchaseReturn.Lines.Single().Price)} (after the 10%)");
        Show("pepsi stock", $"{N(p0.Qty)} -> {N(p1.Qty)}");
        Show("supplier balance", $"{N(sup0)} -> {N(sup1)}");
        Expect(purchaseReturn.LinesNet == 6_750 && p0.Qty - p1.Qty == 20 && sup1 - sup0 == 6_750, "20 pieces out, supplier owed 6,750 less");
        await CheckBooks();

        // 6. A receipt and a payment voucher.
        Title("Vouchers: 10,000 received from the customer, 20,000 paid to the supplier");
        ali0 = await Balance(ali);
        sup0 = await Balance(supplier);
        box0 = await Balance(box);
        var receipt = await Post(new Document { Type = DocumentType.Receipt, AccountId = ali, CashBoxId = box, Amount = 10_000 });
        var payment = await Post(new Document { Type = DocumentType.Payment, AccountId = supplier, CashBoxId = box, Amount = 20_000 });
        ali1 = await Balance(ali);
        sup1 = await Balance(supplier);
        box1 = await Balance(box);
        Show("receipt / payment", $"#{receipt.Number} 10,000 / #{payment.Number} 20,000");
        Show("customer balance", $"{N(ali0)} -> {N(ali1)}");
        Show("supplier balance", $"{N(sup0)} -> {N(sup1)}");
        Show("cash box", $"{N(box0)} -> {N(box1)}");
        Expect(ali0 - ali1 == 10_000 && sup1 - sup0 == 20_000 && box1 - box0 == -10_000, "customer -10,000, supplier -20,000 owed, box -10,000 net");
        await CheckBooks();

        // 7. The reports read the same books.
        Title("Reports on the same data");
        var reports = Svc<ReportService>();
        var trial = await reports.TrialBalance();
        var aging = await reports.DebtAging(DateOnly.FromDateTime(DateTime.Today));
        var stock = await reports.Stock(null);
        Show("trial balance (IQD) debit = credit", $"{N(trial.Where(r => r.Currency == Currency.IQD).Sum(r => r.Debit))} = {N(trial.Where(r => r.Currency == Currency.IQD).Sum(r => r.Credit))}");
        Show("debt aging: customer owes", N(aging.Single(r => r.AccountId == ali).Balance));
        Show("debt aging: supplier is owed", N(aging.Single(r => r.AccountId == supplier).Balance));
        Show("stock report rows", stock.Count);
        Expect(trial.Where(r => r.Currency == Currency.IQD).Sum(r => r.Balance) == 0
               && aging.Single(r => r.AccountId == ali).Balance == await Balance(ali)
               && aging.Single(r => r.AccountId == supplier).Balance == -await Balance(supplier), "reports agree with the balances");
        Console.WriteLine($"{Environment.NewLine}All scenarios passed; the books were checked after every step.");
        Console.WriteLine("Printing and Excel/PDF export of every report are pressed by the screen check: dotnet run --project src/AlRaedSales.UiSmoke");
    }
}
