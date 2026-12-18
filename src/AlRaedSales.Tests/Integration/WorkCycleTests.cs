using AlRaedSales.Tests.Infrastructure;
using Domain;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>
/// The full work cycles of the fix-and-complete round (docs/سجل-الإصلاح.md), one test per cycle, on a throw-away
/// database. Every expected number is worked out by hand in the comments; the books are checked after every posting.
/// Test data: a packaged item (dozen = 4 cartons, carton = 20 pieces) with a price per unit, a plain item, a service,
/// a customer and a supplier with known opening balances, and a cash box with an opening balance.
/// </summary>
public sealed class WorkCycleTests : BooksTest
{
    private int _pack, _piece, _carton, _dozen;   // packaged item and its units
    private int _tea, _teaUnit;                   // plain item
    private int _service, _serviceUnit;           // service
    private DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    private static ProductPrice Sale(decimal v) => new() { PriceKind = ProductPriceKind.Sale, PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = v, IsManual = true };
    private static ProductPrice Buy(decimal v) => new() { PriceKind = ProductPriceKind.Purchase, PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = v, IsManual = true };

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        var products = Svc<ProductDataServices>();
        _pack = (await products.Save(new Product
        {
            Name = "مشروب تجريبي", Kind = ProductKind.Packaged,
            Units =
            [
                new ProductUnit { Name = "قطعة", Factor = 1, IsBase = true, Barcode = "9990000100011", Prices = [Sale(250), Buy(200)] },
                new ProductUnit { Name = "كرتون", Factor = 20, Barcode = "9990000100028", Prices = [Sale(4800), Buy(3800)] },
                new ProductUnit { Name = "درزن", Factor = 80, Barcode = "9990000100035", Prices = [Sale(18000), Buy(14800)] },
            ],
        })).Value;
        var card = (await products.Get(_pack))!;
        _piece = card.Units.Single(u => u.Factor == 1).Id;
        _carton = card.Units.Single(u => u.Factor == 20).Id;
        _dozen = card.Units.Single(u => u.Factor == 80).Id;

        _tea = (await products.Save(new Product { Name = "شاي تجريبي", Units = [new ProductUnit { Name = "قطعة", Factor = 1, IsBase = true, Prices = [Sale(4000), Buy(3000)] }] })).Value;
        _teaUnit = (await products.Get(_tea))!.Units.Single().Id;
        _service = (await products.Save(new Product { Name = "توصيل تجريبي", Kind = ProductKind.Service, Units = [new ProductUnit { Name = "خدمة", Factor = 1, IsBase = true, Prices = [Sale(5000)] }] })).Value;
        _serviceUnit = (await products.Get(_service))!.Units.Single().Id;

        // Opening stock: 5 dozen at 14,800 a dozen = 400 pieces at 185 (value 74,000); 50 tea at 3,000 (value 150,000).
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(_pack, _dozen, 5, 14800), Line(_tea, _teaUnit, 50, 3000)] });
        // Opening balances: the customer owes 400,000, we owe the supplier 100,000, the cash box holds 1,000,000.
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = Customer, Amount = 400_000 });
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = Supplier, Amount = -100_000 });
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Amount = 1_000_000 });
    }

    private async Task<Result<int>> TryPost(Document d)
    {
        var saved = await Docs.SaveDraft(d);
        if (!saved.IsOk) return saved;
        var posted = await Docs.Post(saved.Value, Guid.NewGuid().ToString("N"));
        if (!posted.IsOk) { await Docs.DeleteDraft(saved.Value); return Result<int>.Fail(posted.Code, posted.Detail); }
        await AssertBooks();
        return Result<int>.Ok(saved.Value);
    }

    private async Task<decimal> LastMovementBalance(int product, int? warehouse = null) =>
        (await Svc<ReportService>().ItemMovement(product, Today.AddDays(-1), Today, warehouse)).Last().Balance;

    // ── 6) the store: transfer, count adjustment up and down, damage, stock in and out ─────────────
    [Fact]
    public async Task Store_cycle()
    {
        var second = (await Svc<WarehouseDataServices>().Save(new Warehouse { Name = "مخزن تجريبي 2", Kind = WarehouseKind.Sellable })).Value;
        Assert.Equal((400m, 74_000m), await Stock(_pack, MainWh));

        // transfer 1 carton = 20 pieces at the average 185: main 380 (70,300), second 20 (3,700); no entry
        await Posted(new Document { Type = DocumentType.Transfer, WarehouseId = MainWh, TargetWarehouseId = second, Lines = [Line(_pack, _carton, 1)] });
        Assert.Equal((380m, 70_300m), await Stock(_pack, MainWh));
        Assert.Equal((20m, 3_700m), await Stock(_pack, second));

        // count adjustment +5 pieces at the last purchase/opening cost 185 → 385 (71,225); then −3 at the average → 382 (70,670)
        await Posted(new Document { Type = DocumentType.StockAdjustment, WarehouseId = MainWh, Lines = [Line(_pack, _piece, 5)] });
        Assert.Equal((385m, 71_225m), await Stock(_pack, MainWh));
        await Posted(new Document { Type = DocumentType.StockAdjustment, WarehouseId = MainWh, Lines = [Line(_pack, _piece, -3)] });
        Assert.Equal((382m, 70_670m), await Stock(_pack, MainWh));

        // damage 2 pieces: main 380 (70,300); the damaged warehouse holds them without value; loss 370
        var loss0 = await SysBalance(SystemAccounts.DamageLoss);
        await Posted(new Document { Type = DocumentType.Damage, WarehouseId = MainWh, Lines = [Line(_pack, _piece, 2)] });
        Assert.Equal((380m, 70_300m), await Stock(_pack, MainWh));
        Assert.Equal(2m, (await Stock(_pack, DamagedWh)).Qty);
        Assert.Equal(370m, await SysBalance(SystemAccounts.DamageLoss) - loss0);

        // stock in 1 carton at 4,000 from the supplier: 200 a piece → 400 (74,300); the supplier is owed 4,000 more
        var s0 = await Balance(Supplier);
        await Posted(new Document { Type = DocumentType.StockIn, WarehouseId = MainWh, AccountId = Supplier, Lines = [Line(_pack, _carton, 1, 4000)] });
        Assert.Equal((400m, 74_300m), await Stock(_pack, MainWh));
        Assert.Equal(-4_000m, await Balance(Supplier) - s0);

        // stock out 1 dozen = 80 pieces to an expense at the average 74,300 / 400 = 185.75 → 320 (59,440); expense 14,860
        await Posted(new Document { Type = DocumentType.StockOut, WarehouseId = MainWh, AccountId = ExpenseAcc, Lines = [Line(_pack, _dozen, 1)] });
        Assert.Equal((320m, 59_440m), await Stock(_pack, MainWh));
        Assert.Equal(14_860m, await Balance(ExpenseAcc));

        // more than the second warehouse holds: refused, nothing moves
        var over = await TryPost(new Document { Type = DocumentType.Transfer, WarehouseId = second, TargetWarehouseId = MainWh, Lines = [Line(_pack, _piece, 21)] });
        Assert.Equal("Err_InsufficientStock", over.Detail);
        Assert.Equal((20m, 3_700m), await Stock(_pack, second));

        // stock in or out needs a real counterparty: not the cash customer
        Assert.Equal("Err_AccountRequired", (await Docs.SaveDraft(new Document { Type = DocumentType.StockIn, WarehouseId = MainWh, AccountId = CashCustomer, Lines = [Line(_pack, _piece, 1, 200)] })).Detail);

        // zero and negative quantities are refused on save (negative only allowed in a count adjustment)
        Assert.Equal("Err_QuantityPositive", (await Docs.SaveDraft(new Document { Type = DocumentType.StockIn, WarehouseId = MainWh, AccountId = Supplier, Lines = [Line(_pack, _piece, 0, 200)] })).Detail);
        Assert.Equal("Err_QuantityPositive", (await Docs.SaveDraft(new Document { Type = DocumentType.StockOut, WarehouseId = MainWh, AccountId = ExpenseAcc, Lines = [Line(_pack, _piece, -1)] })).Detail);

        // the movement card explains each balance: opening 400 + 5 − 3 − 2 + 20 − 80 − 20 (out to the second) = 320 in main
        Assert.Equal(320m, await LastMovementBalance(_pack, MainWh));
        Assert.Equal(20m, await LastMovementBalance(_pack, second));
        Assert.Equal(342m, await LastMovementBalance(_pack)); // 320 + 20 + 2 damaged
        var row = (await Svc<ReportService>().Stock(MainWh)).Single(r => r.ProductId == _pack);
        Assert.Equal((320m, 185.75m, 59_440m), (row.Quantity, row.AverageCost!.Value, row.Value!.Value));

        // an item or an account with movements is not deleted; an unused one is
        Assert.Equal(ResultCode.InUse, (await Svc<ProductDataServices>().Delete(_pack)).Code);
        Assert.Equal(ResultCode.InUse, (await Svc<AccountDataServices>().Delete(Supplier)).Code);
        var unused = (await Svc<ProductDataServices>().Save(new Product { Name = "مادة تجريبي غير مستعملة", Units = [new ProductUnit { Name = "قطعة", Factor = 1, IsBase = true }] })).Value;
        Assert.True((await Svc<ProductDataServices>().Delete(unused)).IsOk);
    }

    // ── 2) the sale: cash customer with an amount discount, registered customer with percentages and a partial payment ──
    [Fact]
    public async Task Sale_cycle()
    {
        var cash0 = await Balance(CashBox);

        // cash customer, typed name: 2 cartons (40 pieces) at 4,800 + 3 tea at 4,000 + delivery 5,000 = 26,600 − 1,000 = 25,600, paid in full
        var cashSale = await Posted(new Document
        {
            Type = DocumentType.Sale, AccountId = CashCustomer, CustomerName = "زبون عابر تجريبي", CustomerPhone = "07700000999", WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_pack, _carton, 2, 4800), Line(_tea, _teaUnit, 3, 4000), Line(_service, _serviceUnit, 1, 5000)], HeaderDiscount = 1_000, Paid = 25_600,
        });
        Assert.Equal((360m, 66_600m), await Stock(_pack, MainWh)); // 400 − 40 at 185
        Assert.Equal(47m, (await Stock(_tea, MainWh)).Qty);
        Assert.Equal(25_600m, await Balance(CashBox) - cash0);
        Assert.Equal(0m, await Balance(CashCustomer));
        Assert.Equal("زبون عابر تجريبي", (await Docs.Get(cashSale))!.CustomerName);

        // the cash customer cannot leave anything unpaid
        Assert.Equal("Err_CashCustomerPaysAll", (await TryPost(new Document
        {
            Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, CashBoxId = CashBox, Lines = [Line(_tea, _teaUnit, 1, 4000)], Paid = 3_000,
        })).Detail);

        // registered customer: 1 dozen at 18,000 + 10 pieces at 250 less 10% (25 a piece) = 18,000 + 2,250 = 20,250;
        // invoice discount 10% = 2,025 → net 18,225; paid 5,000 → 13,225 on account
        var c0 = await Balance(Customer);
        var credit = await Posted(new Document
        {
            Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_pack, _dozen, 1, 18000), Line(_pack, _piece, 10, 250, 25)], HeaderDiscount = 2_025, Paid = 5_000,
        });
        Assert.Equal(400_000m, c0);
        Assert.Equal(413_225m, await Balance(Customer));
        Assert.Equal((270m, 49_950m), await Stock(_pack, MainWh)); // 360 − 90
        Assert.Equal(30_600m, await Balance(CashBox) - cash0);
        var listed = (await Docs.List(DocumentType.Sale)).Single(r => r.Id == credit);
        Assert.Equal((18_225m, 5_000m, 13_225m), (listed.Total, listed.Paid, listed.Remaining));

        // more than in stock: refused, nothing moves
        Assert.Equal("Err_InsufficientStock", (await TryPost(new Document
        {
            Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_pack, _piece, 271, 250)],
        })).Detail);
        Assert.Equal(270m, (await Stock(_pack, MainWh)).Qty);

        // edge cases on save: zero and negative quantity, negative price, a discount above the price or the invoice
        Assert.Equal("Err_QuantityPositive", (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_tea, _teaUnit, 0, 4000)] })).Detail);
        Assert.Equal("Err_QuantityPositive", (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_tea, _teaUnit, -2, 4000)] })).Detail);
        Assert.Equal("Err_NegativeAmount", (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_tea, _teaUnit, 1, -4000)] })).Detail);
        Assert.False((await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_tea, _teaUnit, 1, 4000, 4500)] })).IsOk);
        Assert.Equal("Err_DiscountTooLarge", (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_tea, _teaUnit, 1, 4000)], HeaderDiscount = 4_001 })).Detail);

        // posting the same draft twice (a double click) posts it once
        var c1 = await Balance(Customer);
        var twice = (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_tea, _teaUnit, 1, 4000)] })).Value;
        var key = Guid.NewGuid().ToString("N");
        var first = await Docs.Post(twice, key);
        var again = await Docs.Post(twice, key);
        Assert.True(first.IsOk);
        Assert.True(again.IsOk || again.Detail == "Err_AlreadyPosted", again.ToString());
        Assert.Equal(4_000m, await Balance(Customer) - c1);
        Assert.Equal(46m, (await Stock(_tea, MainWh)).Qty);
        await AssertBooks();

        // fractions: 3 pieces at 216.67 = 650.01, kept to the fils
        var c2 = await Balance(Customer);
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_pack, _piece, 3, 216.67m)] });
        Assert.Equal(650.01m, await Balance(Customer) - c2);

        // profit: sales 25,600 + 18,225 + 4,000 + 650.01 = 48,475.01;
        // cost: packaged 40 + 90 + 3 = 133 pieces at 185 = 24,605, tea 4 at 3,000 = 12,000 → 36,605; profit 11,870.01
        var profit = await Svc<ReportService>().Profit(ProfitBy.Invoice, Today, Today);
        Assert.Equal(48_475.01m, profit.Sum(r => r.NetSales));
        Assert.Equal(36_605m, profit.Sum(r => r.Cost));
        Assert.Equal(11_870.01m, profit.Sum(r => r.Profit));

        // reconciliation for this cycle
        Assert.Equal(400m - 40 - 90 - 3, await LastMovementBalance(_pack, MainWh));                 // item = opening − sales
        Assert.Equal(400_000m + 13_225 + 4_000 + 650.01m, await Balance(Customer));                 // customer = opening + unpaid sales
        Assert.Equal(1_000_000m + 25_600 + 5_000, await Balance(CashBox));                          // cash box = opening + receipts
        var statement = await Svc<ReportService>().Statement(Customer, Currency.IQD, Today, Today);
        Assert.Equal(await Balance(Customer), statement.Last().Balance);                             // the statement ends on the balance
    }

    /// <summary>The lines of a posted document, to return from (each return line names the line it returns).</summary>
    private async Task<List<DocumentLine>> LinesOf(int document) => (await Docs.Get(document))!.Lines;

    // ── 1) the purchase: 2 dozen + 3 cartons + 5 pieces, 10% off, part paid ─────────────────────
    [Fact]
    public async Task Purchase_cycle()
    {
        var cash0 = await Balance(CashBox);
        // 2 × 14,800 + 3 × 3,800 + 5 × 200 = 29,600 + 11,400 + 1,000 = 42,000; 10% = 4,200; net 37,800; paid 20,000; remaining 17,800
        var id = await Posted(new Document
        {
            Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_pack, _dozen, 2, 14800), Line(_pack, _carton, 3, 3800), Line(_pack, _piece, 5, 200)], HeaderDiscount = 4_200, Paid = 20_000,
        });
        var row = (await Docs.List(DocumentType.Purchase)).Single(r => r.Id == id);
        Assert.Equal((37_800m, 20_000m, 17_800m), (row.Total, row.Paid, row.Remaining));
        // stock in pieces: 400 + 160 + 60 + 5 = 625; value 74,000 + 37,800 = 111,800; average 111,800 / 625 = 178.88
        Assert.Equal((625m, 111_800m), await Stock(_pack, MainWh));
        var stockRow = (await Svc<ReportService>().Stock(MainWh)).Single(r => r.ProductId == _pack);
        Assert.Equal(178.88m, stockRow.AverageCost);
        // the supplier: we owed 100,000, now 117,800; the cash box paid 20,000
        Assert.Equal(-117_800m, await Balance(Supplier));
        Assert.Equal(-20_000m, await Balance(CashBox) - cash0);
        // the price of each unit is the one typed: the last purchase price of the dozen is kept for the next purchase
        Assert.Equal(3, (await Docs.Get(id))!.Lines.Count);
        // a service cannot be bought on a purchase invoice (an expense voucher is used)
        Assert.Equal("Err_ServiceNoStock", (await Docs.SaveDraft(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh,
            Lines = [Line(_service, _serviceUnit, 1, 5000)] })).Detail);
        // paying more than the invoice is refused
        Assert.Equal("Err_PaidTooLarge", (await Docs.SaveDraft(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_tea, _teaUnit, 1, 3000)], Paid = 3_001 })).Detail);
    }

    // ── 3) returns: part of a sale and part of a purchase, never more than was sold or bought ─────
    [Fact]
    public async Task Returns_cycle()
    {
        // sale of 3 cartons at 4,800 = 14,400 on account: customer 400,000 → 414,400, stock 400 → 340
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(_pack, _carton, 3, 4800)] });
        Assert.Equal(414_400m, await Balance(Customer));
        var saleLine = (await LinesOf(sale)).Single();
        // return 1 carton: customer 409,600, stock 360 (back at the average 185: +3,700)
        var back = await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = _pack, UnitId = _carton, Quantity = 1, Price = 4800, SourceLineId = saleLine.Id }] });
        Assert.Equal(409_600m, await Balance(Customer));
        Assert.Equal((360m, 66_600m), await Stock(_pack, MainWh));
        // 3 more cartons: only 2 are left to return
        Assert.Equal("Err_ReturnExceeds", (await TryPost(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = _pack, UnitId = _carton, Quantity = 3, Price = 4800, SourceLineId = saleLine.Id }] })).Detail);
        Assert.Equal(409_600m, await Balance(Customer));

        // purchase of 2 cartons at 3,800 on account: supplier −100,000 → −107,600; stock 400 (value 66,600 + 7,600 = 74,200)
        var purchase = await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(_pack, _carton, 2, 3800)] });
        Assert.Equal(-107_600m, await Balance(Supplier));
        Assert.Equal((400m, 74_200m), await Stock(_pack, MainWh));
        var buyLine = (await LinesOf(purchase)).Single();
        // return 1 carton at its purchase cost 3,800: supplier −103,800; stock 380 (74,200 − 3,800 = 70,400)
        await Posted(new Document { Type = DocumentType.PurchaseReturn, AccountId = Supplier, WarehouseId = MainWh, SourceDocumentId = purchase,
            Lines = [new DocumentLine { ProductId = _pack, UnitId = _carton, Quantity = 1, Price = 3800, SourceLineId = buyLine.Id }] });
        Assert.Equal(-103_800m, await Balance(Supplier));
        Assert.Equal((380m, 70_400m), await Stock(_pack, MainWh));
        Assert.Equal("Err_ReturnExceeds", (await TryPost(new Document { Type = DocumentType.PurchaseReturn, AccountId = Supplier, WarehouseId = MainWh, SourceDocumentId = purchase,
            Lines = [new DocumentLine { ProductId = _pack, UnitId = _carton, Quantity = 2, Price = 3800, SourceLineId = buyLine.Id }] })).Detail);

        // the reports carry the return: sales 14,400, returns 4,800, net 9,600; cost 40 pieces at 185 = 7,400; profit 2,200
        var profit = await Svc<ReportService>().Profit(ProfitBy.Customer, Today, Today);
        Assert.Equal((14_400m, 4_800m, 9_600m, 7_400m, 2_200m),
            (profit.Sum(r => r.Sales), profit.Sum(r => r.Returns), profit.Sum(r => r.NetSales), profit.Sum(r => r.Cost), profit.Sum(r => r.Profit)));
        var returns = await Svc<ReportService>().Documents(DocumentType.SaleReturn, Today, Today);
        Assert.Equal(4_800m, returns.Single(r => r.DocumentId == back).Net);
    }

    // ── 4) vouchers: a receipt from the customer and a payment to the supplier ──────────────────
    [Fact]
    public async Task Vouchers_cycle()
    {
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 50_000 });
        Assert.Equal(350_000m, await Balance(Customer));       // 400,000 − 50,000
        Assert.Equal(1_050_000m, await Balance(CashBox));      // 1,000,000 + 50,000
        await Posted(new Document { Type = DocumentType.Payment, AccountId = Supplier, CashBoxId = CashBox, Amount = 30_000 });
        Assert.Equal(-70_000m, await Balance(Supplier));       // we owe 100,000 − 30,000
        Assert.Equal(1_020_000m, await Balance(CashBox));

        var reports = Svc<ReportService>();
        var customer = await reports.Statement(Customer, Currency.IQD, Today, Today);
        Assert.Equal(350_000m, customer.Last().Balance);
        Assert.Contains(customer, r => r.Type == DocumentType.Receipt && r.Credit == 50_000);
        Assert.Equal(-70_000m, (await reports.Statement(Supplier, Currency.IQD, Today, Today)).Last().Balance);
        var box = (await reports.CashBoxDay(Today, Today)).Single(r => r.CashBoxId == CashBox && r.Currency == Currency.IQD);
        Assert.Equal((1_050_000m, 30_000m, 1_020_000m), (box.In, box.Out, box.Closing));

        // no amount, a negative amount, or no cash box: refused
        Assert.False((await Docs.SaveDraft(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 0 })).IsOk);
        Assert.False((await Docs.SaveDraft(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = -5 })).IsOk);
        Assert.Equal("Err_CashBoxRequired", (await Docs.SaveDraft(new Document { Type = DocumentType.Payment, AccountId = Supplier, Amount = 5_000 })).Detail);
    }

    // ── 5) a posted document is not edited; cancelling it brings every number back exactly ───────
    [Fact]
    public async Task Edit_and_cancel_cycle()
    {
        async Task<(decimal, decimal, decimal, decimal, decimal, decimal)> Snapshot()
        {
            var (q, v) = await Stock(_pack, MainWh);
            return (q, v, await Balance(Customer), await Balance(Supplier), await Balance(CashBox), (await Stock(_tea, MainWh)).Qty);
        }
        var before = await Snapshot();

        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_pack, _dozen, 1, 18000), Line(_tea, _teaUnit, 2, 4000)], Paid = 8_000 });
        Assert.NotEqual(before, await Snapshot());
        // editing the posted invoice is refused: it is reversed by a linked document instead
        var posted = (await Docs.Get(sale))!;
        posted.Lines[0].Quantity = 2;
        Assert.Equal("Err_PostedReadOnly", (await Docs.SaveDraft(posted)).Detail);
        Assert.True((await Docs.Reverse(sale, "خطأ في الكمية", Guid.NewGuid().ToString("N"))).IsOk);
        await AssertBooks();
        Assert.Equal(before, await Snapshot());
        Assert.False((await Docs.Reverse(sale, "مرة ثانية", Guid.NewGuid().ToString("N"))).IsOk);

        var purchase = await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_pack, _dozen, 1, 14800)], Paid = 4_800 });
        Assert.NotEqual(before, await Snapshot());
        Assert.True((await Docs.Reverse(purchase, "مورد خطأ", Guid.NewGuid().ToString("N"))).IsOk);
        await AssertBooks();
        Assert.Equal(before, await Snapshot());

        // a reversal needs a reason
        var other = await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 1_000 });
        Assert.Equal("Err_ReasonRequired", (await Docs.Reverse(other, " ", Guid.NewGuid().ToString("N"))).Detail);
    }

    // ── 8) reconciliation after every kind of document ───────────────────────────────────────
    [Fact]
    public async Task Full_reconciliation()
    {
        var second = (await Svc<WarehouseDataServices>().Save(new Warehouse { Name = "مخزن تجريبي 2", Kind = WarehouseKind.Sellable })).Value;
        // 1. purchase (cycle 1): +225 pieces for 37,800, paid 20,000 → average 178.88
        var purchase = await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_pack, _dozen, 2, 14800), Line(_pack, _carton, 3, 3800), Line(_pack, _piece, 5, 200)], HeaderDiscount = 4_200, Paid = 20_000 });
        // 2. cash sale: 1 carton at 4,800 (cost 20 × 178.88 = 3,577.60)
        await Posted(new Document { Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, CashBoxId = CashBox, Lines = [Line(_pack, _carton, 1, 4800)], Paid = 4_800 });
        // 3. credit sale: 2 dozen at 18,000 = 36,000 less 10% = 32,400, paid 10,000 (cost 160 × 178.88 = 28,620.80)
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            Lines = [Line(_pack, _dozen, 2, 18000)], HeaderDiscount = 3_600, Paid = 10_000 });
        // 4. sale return of 1 dozen: half the line, after its discount = 16,200 (back at 178.88: 14,310.40)
        var saleLine = (await LinesOf(sale)).Single();
        await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = _pack, UnitId = _dozen, Quantity = 1, Price = 18000, SourceLineId = saleLine.Id }] });
        // 5. purchase return of 1 dozen: half of the dozen line after its discount = 26,640 / 2 = 13,320
        var dozenLine = (await LinesOf(purchase)).Single(l => l.UnitId == _dozen);
        await Posted(new Document { Type = DocumentType.PurchaseReturn, AccountId = Supplier, WarehouseId = MainWh, SourceDocumentId = purchase,
            Lines = [new DocumentLine { ProductId = _pack, UnitId = _dozen, Quantity = 1, Price = 14800, SourceLineId = dozenLine.Id }] });
        // 6–7. receipt 100,000 from the customer, payment 50,000 to the supplier
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 100_000 });
        await Posted(new Document { Type = DocumentType.Payment, AccountId = Supplier, CashBoxId = CashBox, Amount = 50_000 });
        // 8. count +5 and −3, damage 2, transfer 1 carton to the second warehouse
        await Posted(new Document { Type = DocumentType.StockAdjustment, WarehouseId = MainWh, Lines = [Line(_pack, _piece, 5)] });
        await Posted(new Document { Type = DocumentType.StockAdjustment, WarehouseId = MainWh, Lines = [Line(_pack, _piece, -3)] });
        await Posted(new Document { Type = DocumentType.Damage, WarehouseId = MainWh, Lines = [Line(_pack, _piece, 2)] });
        await Posted(new Document { Type = DocumentType.Transfer, WarehouseId = MainWh, TargetWarehouseId = second, Lines = [Line(_pack, _carton, 1)] });

        // item = opening + purchases − sales + sale returns − purchase returns ± counts (damage and transfers move, not remove)
        var item = 400m + 225 - 20 - 160 + 80 - 80 + 5 - 3;
        Assert.Equal(447m, item);
        Assert.Equal(item, await LastMovementBalance(_pack));
        Assert.Equal(item - 2, (await Stock(_pack, MainWh)).Qty + (await Stock(_pack, second)).Qty); // sellable: 425 + 20
        Assert.Equal((425m, 20m, 2m), ((await Stock(_pack, MainWh)).Qty, (await Stock(_pack, second)).Qty, (await Stock(_pack, DamagedWh)).Qty));

        // customer = opening + credit sales − returns − receipts
        Assert.Equal(400_000m + (32_400 - 10_000) - 16_200 - 100_000, await Balance(Customer)); // 306,200
        // supplier = opening + credit purchases − returns − payments (what we owe: minus on the books)
        Assert.Equal(-(100_000m + (37_800 - 20_000) - 13_320 - 50_000), await Balance(Supplier)); // −54,480
        // cash box = opening + every receipt − every payment
        Assert.Equal(1_000_000m - 20_000 + 4_800 + 10_000 + 100_000 - 50_000, await Balance(CashBox)); // 1,044,800
        // profit = net sales − cost of what was sold: (4,800 + 32,400 − 16,200) − (3,577.60 + 28,620.80 − 14,310.40) = 21,000 − 17,888 = 3,112
        var profit = await Svc<ReportService>().Profit(ProfitBy.Invoice, Today, Today);
        Assert.Equal(21_000m, profit.Sum(r => r.NetSales));
        Assert.Equal(17_888m, profit.Sum(r => r.Cost));
        Assert.Equal(3_112m, profit.Sum(r => r.Profit));
        // the statements end on the balances, and the trial balance is zero
        Assert.Equal(await Balance(Customer), (await Svc<ReportService>().Statement(Customer, Currency.IQD, Today, Today)).Last().Balance);
        Assert.Equal(await Balance(Supplier), (await Svc<ReportService>().Statement(Supplier, Currency.IQD, Today, Today)).Last().Balance);
        var trial = await Svc<ReportService>().TrialBalance();
        Assert.Equal(trial.Sum(r => r.Debit), trial.Sum(r => r.Credit));
    }
}
