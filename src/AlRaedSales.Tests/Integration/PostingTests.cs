using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Posting;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

public class CalcTests
{
    [Fact]
    public void Header_discount_spreads_by_value_with_the_remainder_on_the_last_line()
    {
        var net = Calc.DistributeHeaderDiscount([1000m, 2000m, 3000m], 100m);
        Assert.Equal(5900m, net.Sum());
        Assert.Equal(983.3333m, net[0]);
        Assert.Equal(1966.6667m, net[1]);
        Assert.Equal(2950m, net[2]);
    }

    [Fact]
    public void Line_discount_is_per_unit_as_in_analysis_page_14()
    {
        // 4 units × (1,600 − 100) = 6,000
        Assert.Equal(6000m, Calc.LineGross(4, 1600, 100));
    }

    [Fact]
    public void Value_out_takes_everything_when_the_whole_quantity_leaves()
    {
        Assert.Equal(1000m, Calc.ValueOut(3, 1000m, 3));
        Assert.Equal(333.3333m, Calc.ValueOut(3, 1000m, 1));
    }

    [Fact]
    public void Specific_out_writes_off_leftovers_and_shortfalls()
    {
        Assert.Equal((0m, 50m), Calc.ValueAfterSpecificOut(2, 2050m, 2, 2000m));   // nothing left, 50 left over
        Assert.Equal((0m, -100m), Calc.ValueAfterSpecificOut(3, 900m, 1, 1000m));  // value would go negative
        Assert.Equal((1500m, 0m), Calc.ValueAfterSpecificOut(3, 2500m, 1, 1000m));
    }

    [Fact]
    public void Installments_of_page_7_and_rounding_and_month_end()
    {
        var s = Calc.Schedule(90_000, 4, new DateOnly(2026, 1, 31));
        Assert.All(s, x => Assert.Equal(22_500m, x.Amount));
        Assert.Equal(new DateOnly(2026, 2, 28), s[1].Due); // February has no 31st
        var odd = Calc.Schedule(100_000, 3, new DateOnly(2026, 1, 1));
        Assert.Equal(33_250m, odd[0].Amount);   // 33,333 → nearest 250
        Assert.Equal(33_500m, odd[2].Amount);   // remainder on the last
        Assert.Equal(100_000m, odd.Sum(x => x.Amount));
    }

    [Fact]
    public void Oldest_first_pays_22500_then_7500_of_page_7()
    {
        Assert.Equal([22_500m, 7_500m, 0m, 0m], Calc.OldestFirst([22_500m, 22_500m, 22_500m, 22_500m], 30_000m));
    }
}

/// <summary>Analysis p.14 step by step, with the expected numbers computed by hand in the comments.</summary>
public class Page14ExampleTests : BooksTest
{
    [Fact]
    public async Task Page_14_example_reproduces_the_document_numbers()
    {
        var (item, unit, _) = await Product("Item", retail: 1_600);

        // Opening: 10 units at 1,000 (inventory 10,000) and a cash box with 50,000.
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 10, 1_000)] });
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Amount = 50_000 });
        Assert.Equal((10m, 10_000m), await Stock(item));
        Assert.Equal(50_000m, await Balance(CashBox));

        // Purchase 20 for 20,000 cash: stock 30, cash 30,000.
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox, Paid = 20_000,
            Lines = [Line(item, unit, 20, 1_000)] });
        Assert.Equal(30m, (await Stock(item)).Qty);
        Assert.Equal(30_000m, await Balance(CashBox));

        // Sale 4 at 1,600 with 100 off each = 6,000; 2,500 received: stock 26, customer 3,500, cash 32,500.
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            Paid = 2_500, PriceLevel = PriceLevel.Retail, Lines = [Line(item, unit, 4, 1_600, 100)] });
        Assert.Equal(26m, (await Stock(item)).Qty);
        Assert.Equal(3_500m, await Balance(Customer));
        Assert.Equal(32_500m, await Balance(CashBox));

        // Receipt 1,500 allocated to the invoice: customer 2,000, cash 34,000.
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 1_500,
            Applications = [new PaymentApplication { DocumentId = sale, Amount = 1_500 }] });
        Assert.Equal(2_000m, await Balance(Customer));
        Assert.Equal(34_000m, await Balance(CashBox));

        // Return of one sound unit at 1,500, taken off the remaining: stock 27, customer 500, cash unchanged.
        var saleDoc = (await Docs.Get(sale))!;
        await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = item, UnitId = unit, Quantity = 1, Price = 1_500, SourceLineId = saleDoc.Lines[0].Id }] });
        Assert.Equal(27m, (await Stock(item)).Qty);
        Assert.Equal(500m, await Balance(Customer));
        Assert.Equal(34_000m, await Balance(CashBox));

        // End: net sales 4,500, cost of sales 3,000, gross profit 1,500, inventory 27,000 = inventory account.
        Assert.Equal(-4_500m, await SysBalance(SystemAccounts.Sales));
        Assert.Equal(3_000m, await SysBalance(SystemAccounts.CostOfSales));
        Assert.Equal(27_000m, (await Stock(item)).Value);
        Assert.Equal(27_000m, await SysBalance(SystemAccounts.Inventory));

        // Reports agree with the books.
        var today = DateOnly.FromDateTime(DateTime.Today);
        var profit = await Svc<ReportService>().Profit(ProfitBy.Product, today, today);
        Assert.Equal(4_500m, profit.Single().NetSales);
        Assert.Equal(3_000m, profit.Single().Cost);
        Assert.Equal(1_500m, profit.Single().Profit);
        var general = await Svc<ReportService>().Documents(DocumentType.Sale, today, today);
        var detailed = await Svc<ReportService>().Documents(DocumentType.Sale, today, today, detailed: true);
        Assert.Equal(general.Sum(r => r.Net), detailed.Sum(r => r.Net));
        var statement = await Svc<ReportService>().Statement(Customer, Currency.IQD, today, today);
        Assert.Equal(500m, statement.Last().Balance);
        Assert.Equal(500m, (await Docs.List(DocumentType.Sale)).Single(r => r.Id == sale).Remaining);
    }
}

public class StatementReportTests : BooksTest
{
    [Fact]
    public async Task Statement_keeps_iqd_and_usd_balances_independent()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        Assert.True((await Svc<ExchangeRateDataServices>().Save(new ExchangeRate { Date = today, UsdToIqd = 1_300 })).IsOk);
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 1_200 });
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox,
            Amount = 25, Currency = Currency.USD });

        var rows = await Svc<ReportService>().StatementBothCurrencies(Customer, today, today);
        Assert.Equal(3, rows.Count);
        Assert.Equal(await Balance(Customer, Currency.IQD), rows[^1].BalanceIqd);
        Assert.Equal(await Balance(Customer, Currency.USD), rows[^1].BalanceUsd);
        Assert.All(rows.Skip(1), row =>
        {
            var hasIqd = row.DebitIqd != 0 || row.CreditIqd != 0;
            var hasUsd = row.DebitUsd != 0 || row.CreditUsd != 0;
            Assert.NotEqual(hasIqd, hasUsd);
        });

        var all = await Svc<ReportService>().StatementBothCurrencies(Customer, null, null);
        Assert.Equal(3, all.Count);
        Assert.Equal(rows[^1].BalanceIqd, all[^1].BalanceIqd);
        Assert.Equal(rows[^1].BalanceUsd, all[^1].BalanceUsd);

        var openingOnly = await Svc<ReportService>().StatementBothCurrencies(Customer, today.AddDays(1), today.AddDays(1));
        Assert.Single(openingOnly);
        Assert.Equal(rows[^1].BalanceIqd, openingOnly[0].BalanceIqd);
        Assert.Equal(rows[^1].BalanceUsd, openingOnly[0].BalanceUsd);
    }
}

/// <summary>Analysis p.7: sale 100,000, 10,000 paid, 4 dues of 22,500, then 30,000 received.</summary>
public class Page7ExampleTests : BooksTest
{
    [Fact]
    public async Task Page_7_installments_pay_oldest_first()
    {
        var (item, unit, _) = await Product("Fridge");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 70_000)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            Paid = 10_000, Lines = [Line(item, unit, 1, 100_000)] });

        var plans = Svc<InstallmentService>();
        var planId = await plans.CreatePlan(sale, 4, DateOnly.FromDateTime(DateTime.Today).AddMonths(1), "Guarantor G");
        Assert.True(planId.IsOk, planId.ToString());
        var dues = await plans.Dues(saleId: sale);
        Assert.Equal(4, dues.Count);
        Assert.All(dues, d => Assert.Equal(22_500m, d.Amount));

        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 30_000,
            Applications = [new PaymentApplication { DocumentId = sale, Amount = 30_000 }] });
        dues = await plans.Dues(saleId: sale);
        Assert.Equal(22_500m, dues[0].Paid);
        Assert.Equal(7_500m, dues[1].Paid);
        Assert.Equal(15_000m, dues[1].Remaining);
        Assert.Equal(60_000m, dues.Sum(d => d.Remaining));
        Assert.Equal(60_000m, await Balance(Customer));

        // A return on a sale whose plan has paid dues is refused (docs/01 §3).
        var src = (await Docs.Get(sale))!;
        var ret = await Docs.SaveDraft(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = item, UnitId = unit, Quantity = 1, Price = 100_000, SourceLineId = src.Lines[0].Id }] });
        Assert.Equal("Err_PlanHasPayments", (await Docs.Post(ret.Value)).Detail);
    }

    [Fact]
    public async Task Installment_plan_posts_down_payment_and_keeps_guarantor_details()
    {
        var (item, unit, _) = await Product("Installment down payment item");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 2, 5_000)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh,
            Lines = [Line(item, unit, 1, 100_000)] });
        var firstDue = DateOnly.FromDateTime(DateTime.Today).AddMonths(1);
        var plans = Svc<InstallmentService>();

        var preview = await plans.Preview(sale, 4, firstDue, 20_000);
        Assert.True(preview.IsOk);
        Assert.Equal(80_000m, preview.Value!.Sum(x => x.Amount));

        var created = await plans.CreatePlan(sale, 4, firstDue, "Guarantor G", "07712345678", "Main Street", 20_000, CashBox);
        Assert.True(created.IsOk, created.ToString());
        var dues = await plans.Dues(saleId: sale);
        Assert.Equal(4, dues.Count);
        Assert.All(dues, d => Assert.Equal(20_000m, d.Amount));
        Assert.Equal("Guarantor G", dues[0].GuarantorName);
        Assert.Equal("07712345678", dues[0].GuarantorPhone);
        Assert.Equal("Main Street", dues[0].GuarantorAddress);
        Assert.Equal(20_000m, dues[0].DownPayment);
        Assert.Equal(80_000m, (await Docs.List(DocumentType.Sale, accountId: Customer)).Single(r => r.Id == sale).Remaining);
        Assert.Equal(20_000m, (await Docs.List(DocumentType.Receipt, accountId: Customer, includeDrafts: false)).Single().Total);
        await AssertBooks();
    }

    [Fact]
    public async Task Installment_plan_requires_a_named_phone_customer_and_rejects_cash_customer()
    {
        var (item, unit, _) = await Product("Installment item");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 2, 5_000)] });

        var noPhoneCustomer = (await Svc<AccountDataServices>().Save(new Account { Name = "No phone", Kind = AccountKind.Customer })).Value;
        var creditSale = await Posted(new Document { Type = DocumentType.Sale, AccountId = noPhoneCustomer, WarehouseId = MainWh,
            Lines = [Line(item, unit, 1, 10_000)] });
        var plans = Svc<InstallmentService>();
        var firstDue = DateOnly.FromDateTime(DateTime.Today).AddMonths(1);
        Assert.Equal("Err_InstallmentCustomerRequired", (await plans.CreatePlan(creditSale, 2, firstDue, null)).Detail);

        var cashSale = await Posted(new Document { Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, CashBoxId = CashBox,
            Paid = 10_000, Lines = [Line(item, unit, 1, 10_000)] });
        Assert.Equal("Err_InstallmentCustomerRequired", (await plans.CreatePlan(cashSale, 2, firstDue, null)).Detail);
    }

    [Fact]
    public async Task Installment_discount_needs_its_own_permission_and_is_booked_separately()
    {
        var (item, unit, _) = await Product("TV");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 50_000)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 90_000)] });
        Assert.True((await Svc<InstallmentService>().CreatePlan(sale, 4, DateOnly.FromDateTime(DateTime.Today).AddMonths(1), null)).IsOk);

        var draft = await Docs.SaveDraft(new Document { Type = DocumentType.InstallmentDiscount, AccountId = Customer, SourceDocumentId = sale, Amount = 2_500 });
        Assert.True(draft.IsOk); // the admin has every permission
        Assert.True((await Docs.Post(draft.Value)).IsOk);
        await AssertBooks();
        Assert.Equal(2_500m, await SysBalance(SystemAccounts.InstallmentDiscount));
        Assert.Equal(2_500m, (await Svc<InstallmentService>().Dues(saleId: sale))[0].Discounted);

        // An accountant manages installments but has no discount permission by default.
        await SignInAs(RoleCodes.Accountant, "acc");
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            Docs.SaveDraft(new Document { Type = DocumentType.InstallmentDiscount, AccountId = Customer, SourceDocumentId = sale, Amount = 100 }));
    }
}

public class ConcurrencyTests : BooksTest
{
    [Fact]
    public async Task Twenty_parallel_postings_get_consecutive_numbers()
    {
        var (item, unit, _) = await Product("Pen");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 100, 100)] });
        var drafts = new List<int>();
        for (var i = 0; i < 20; i++)
            drafts.Add((await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh,
                Lines = [Line(item, unit, 1, 250)] })).Value);

        var results = await Task.WhenAll(drafts.Select(id => Task.Run(() => Docs.Post(id))));
        Assert.All(results, r => Assert.True(r.IsOk, r.ToString()));
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), results.Select(r => r.Value!.Number).Order());
        Assert.Equal(80m, (await Stock(item)).Qty);
        await AssertBooks();
    }

    [Fact]
    public async Task Two_cashiers_selling_the_last_unit_at_once_only_one_succeeds()
    {
        var (item, unit, _) = await Product("Last one", retail: 1_000);
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 600)] });
        var a = (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, CashBoxId = CashBox,
            Paid = 1_000, Lines = [Line(item, unit, 1, 1_000)] })).Value;
        var b = (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, CashBoxId = CashBox,
            Paid = 1_000, Lines = [Line(item, unit, 1, 1_000)] })).Value;

        var results = await Task.WhenAll(Task.Run(() => Docs.Post(a)), Task.Run(() => Docs.Post(b)));
        Assert.Single(results, r => r.IsOk);
        Assert.Equal("Err_InsufficientStock", results.Single(r => !r.IsOk).Detail);
        Assert.Equal(1_000m, await Balance(CashBox)); // received once
        Assert.Equal(0m, (await Stock(item)).Qty);
        await AssertBooks();
    }

    [Fact]
    public async Task Two_concurrent_returns_never_exceed_the_original_line()
    {
        var (item, unit, _) = await Product("Cup");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 5, 100)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 300)] });
        var srcLine = (await Docs.Get(sale))!.Lines[0].Id;
        Document Ret() => new() { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = item, UnitId = unit, Quantity = 1, Price = 300, SourceLineId = srcLine }] };
        var r1 = (await Docs.SaveDraft(Ret())).Value;
        var r2 = (await Docs.SaveDraft(Ret())).Value;
        // the invoice is locked while each return posts, so only one can take the single sold cup back
        var results = await Task.WhenAll(Task.Run(() => Docs.Post(r1)), Task.Run(() => Docs.Post(r2)));
        Assert.Single(results, r => r.IsOk);
        Assert.Equal("Err_ReturnExceeds", results.Single(r => !r.IsOk).Detail);
        Assert.Equal(5m, (await Stock(item)).Qty);
        await AssertBooks();
    }
}

public class DocumentRuleTests : BooksTest
{
    [Fact]
    public async Task A_purchase_keeps_the_phone_and_address_typed_on_it_but_no_customer_name()
    {
        var (item, unit, _) = await Product("Supplier contact item", retail: 1_000);
        var id = await Posted(new Document
        {
            Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh,
            CustomerName = "Not kept", CustomerPhone = "07700000009", CustomerAddress = "Basra, warehouse 2",
            Lines = [Line(item, unit, 2, 500)],
        });
        var saved = (await Docs.Get(id))!;
        Assert.Null(saved.CustomerName);
        Assert.Equal("07700000009", saved.CustomerPhone);
        Assert.Equal("Basra, warehouse 2", saved.CustomerAddress);
        Assert.Equal(Supplier, saved.AccountId);
    }

    [Fact]
    public async Task Guest_customer_details_are_saved_without_changing_the_accounting_posting()
    {
        var (item, unit, _) = await Product("Guest item", retail: 1_000);
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 2, 500)] });

        var draft = await Docs.SaveDraft(new Document
        {
            Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, CashBoxId = CashBox, Paid = 1_000,
            CustomerName = "Guest customer", CustomerPhone = "07123456789", CustomerAddress = "Basra, Al-Jazaer St.",
            Lines = [Line(item, unit, 1, 1_000)],
        });
        Assert.True(draft.IsOk, draft.ToString());
        Assert.Equal(0m, await Balance(CashCustomer));
        Assert.Equal(0m, await Balance(CashBox));
        Assert.Equal((2m, 1_000m), await Stock(item));

        var posted = await Docs.Post(draft.Value);
        Assert.True(posted.IsOk, posted.ToString());
        var saved = (await Docs.Get(draft.Value))!;
        Assert.Equal(CashCustomer, saved.AccountId);
        Assert.Equal("Guest customer", saved.CustomerName);
        Assert.Equal("07123456789", saved.CustomerPhone);
        Assert.Equal("Basra, Al-Jazaer St.", saved.CustomerAddress);
        Assert.Equal("Guest customer", (await Docs.List(DocumentType.Sale)).Single().AccountName);
        // The previous-lists report shows the typed name, not the cash customer account.
        var today = DateOnly.FromDateTime(DateTime.Today);
        Assert.Equal("Guest customer", (await Svc<ReportService>().Documents(DocumentType.Sale, today, today)).Single().Account);
        Assert.Equal("Guest customer", (await Svc<ReportService>().Documents(DocumentType.Sale, today, today, detailed: true)).Single().Account);
        Assert.Equal(0m, await Balance(CashCustomer));
        Assert.Equal(1_000m, await Balance(CashBox));
        Assert.Equal((1m, 500m), await Stock(item));

        var profit = await Svc<ReportService>().Profit(ProfitBy.Product, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today));
        Assert.Equal((1_000m, 500m, 500m), (profit.Single().NetSales, profit.Single().Cost, profit.Single().Profit));
        await AssertBooks();
    }

    [Fact]
    public async Task Quotation_does_not_move_stock_and_converts_once_and_a_resent_key_posts_once()
    {
        var (item, unit, _) = await Product("Chair", retail: 5_000);
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 3, 3_000)] });
        var quote = await Posted(new Document { Type = DocumentType.Quotation, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(item, unit, 2, 5_000)] });
        Assert.Equal(3m, (await Stock(item)).Qty);

        var s1 = await Docs.ConvertQuotation(quote);
        var s2 = await Docs.ConvertQuotation(quote);
        Assert.Equal(s1.Value, s2.Value);
        var p1 = await Docs.Post(s1.Value, "key-1");
        var p2 = await Docs.Post(s1.Value, "key-1");
        Assert.True(p1.IsOk && p2.IsOk);
        Assert.Equal(p1.Value, p2.Value);
        Assert.Equal(1m, (await Stock(item)).Qty);
        await AssertBooks();
    }

    [Fact]
    public async Task Credit_purchase_partial_payment_and_a_return_larger_than_left_is_refused()
    {
        var (item, unit, _) = await Product("Box");
        var purchase = await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 10, 1_000)] });
        Assert.Equal(-10_000m, await Balance(Supplier));
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Amount = 20_000 });
        await Posted(new Document { Type = DocumentType.Payment, AccountId = Supplier, CashBoxId = CashBox, Amount = 4_000,
            Applications = [new PaymentApplication { DocumentId = purchase, Amount = 4_000 }] });
        var line = (await Docs.Get(purchase))!.Lines[0].Id;
        await Posted(new Document { Type = DocumentType.PurchaseReturn, AccountId = Supplier, WarehouseId = MainWh, SourceDocumentId = purchase,
            Lines = [new DocumentLine { ProductId = item, UnitId = unit, Quantity = 3, SourceLineId = line }] });
        Assert.Equal(3_000m, (await Docs.List(DocumentType.Purchase)).Single(r => r.Id == purchase).Remaining);
        Assert.Equal(7m, (await Stock(item)).Qty);

        var tooMuch = await Docs.SaveDraft(new Document { Type = DocumentType.PurchaseReturn, AccountId = Supplier, WarehouseId = MainWh,
            SourceDocumentId = purchase, Lines = [new DocumentLine { ProductId = item, UnitId = unit, Quantity = 8, SourceLineId = line }] });
        Assert.Equal("Err_ReturnExceeds", (await Docs.Post(tooMuch.Value)).Detail);
        Assert.Equal(7m, (await Stock(item)).Qty);
    }

    [Fact]
    public async Task Transfer_gives_two_opposite_movements_and_damage_goes_to_the_damaged_store_without_value()
    {
        var (item, unit, _) = await Product("Vase");
        var b = (await Svc<WarehouseDataServices>().Save(new Warehouse { Name = "Branch B", Kind = WarehouseKind.Sellable })).Value;
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 10, 600)] });
        var transfer = await Posted(new Document { Type = DocumentType.Transfer, WarehouseId = MainWh, TargetWarehouseId = b, Lines = [Line(item, unit, 3)] });
        await using (var db = Factory.Create())
            Assert.Equal([-3m, 3m], (await db.StockMovements.Where(m => m.DocumentId == transfer).Select(m => m.BaseQuantity).ToListAsync()).Order());
        Assert.Equal((3m, 1_800m), await Stock(item, b));

        await Posted(new Document { Type = DocumentType.Damage, WarehouseId = b, Lines = [Line(item, unit, 1)] });
        Assert.Equal((2m, 1_200m), await Stock(item, b));
        Assert.Equal((1m, 0m), await Stock(item, DamagedWh));
        Assert.Equal(600m, await SysBalance(SystemAccounts.DamageLoss));

        var same = await Docs.SaveDraft(new Document { Type = DocumentType.Transfer, WarehouseId = MainWh, TargetWarehouseId = MainWh, Lines = [Line(item, unit, 1)] });
        Assert.Equal("Err_SameWarehouse", same.Detail);
    }

    [Fact]
    public async Task Carton_of_12_two_cartons_in_three_pieces_out_leaves_21()
    {
        var (item, piece, carton) = await Product("Soap", cartonFactor: 12, cartonBarcode: "CARTON-12");
        var hit = await Svc<ProductDataServices>().FindByBarcode("CARTON-12");
        Assert.Equal(12m, hit!.Factor);
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, carton, 2, 12_000)] });
        Assert.Equal(24m, (await Stock(item)).Qty);
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(item, piece, 3, 1_500)] });
        Assert.Equal((21m, 21_000m), await Stock(item));
    }

    [Fact]
    public async Task Reversal_restores_the_books_and_waits_for_dependants()
    {
        var (item, unit, _) = await Product("Lamp");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 5, 1_000)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(item, unit, 2, 1_500)] });
        var receipt = await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 1_000,
            Applications = [new PaymentApplication { DocumentId = sale, Amount = 1_000 }] });

        Assert.Equal("Err_HasDependants", (await Docs.Reverse(sale, "mistake")).Detail);
        Assert.Equal("Err_ReasonRequired", (await Docs.Reverse(receipt, " ")).Detail);
        Assert.True((await Docs.Reverse(receipt, "wrong amount")).IsOk);
        await AssertBooks();
        Assert.True((await Docs.Reverse(sale, "mistake")).IsOk);
        await AssertBooks();
        Assert.Equal((5m, 5_000m), await Stock(item));
        Assert.Equal(0m, await Balance(Customer));
        Assert.Equal(0m, await Balance(CashBox));
        Assert.Equal(DocumentStatus.Reversed, (await Docs.Get(sale))!.Status);
        Assert.Equal("Err_PostedReadOnly", (await Docs.DeleteDraft(sale)).Detail);

        await using var db = Factory.Create();
        Assert.Equal(2, await db.AuditLog.CountAsync(a => a.Action == "Reverse"));
    }

    [Fact]
    public async Task Dollar_purchase_and_sale_keep_each_currency_balanced()
    {
        Assert.True((await Svc<ExchangeRateDataServices>().Save(new ExchangeRate { Date = DateOnly.FromDateTime(DateTime.Today), UsdToIqd = 1_500 })).IsOk);
        var (item, unit, _) = await Product("Phone");
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Currency = Currency.USD,
            Lines = [Line(item, unit, 2, 100)] });
        Assert.Equal((2m, 300_000m), await Stock(item));           // 2 × 100 USD × 1,500
        Assert.Equal(-200m, await Balance(Supplier, Currency.USD));
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Currency = Currency.USD,
            Lines = [Line(item, unit, 1, 150)] });
        Assert.Equal(150m, await Balance(Customer, Currency.USD));
        Assert.Equal(150_000m, await SysBalance(SystemAccounts.CostOfSales));
    }

    [Fact]
    public async Task Zero_cost_margin_is_not_computable_and_reports_include_the_whole_last_day()
    {
        var (item, unit, _) = await Product("Gift", retail: 0);
        await Posted(new Document { Type = DocumentType.StockIn, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 1)] });
        var (free, freeUnit, _) = await Product("Freebie");
        await using (var db = Factory.Create())
        {
            // A zero-cost item: received at no value through an adjustment is refused, so post a zero-value opening.
        }
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(free, freeUnit, 1, 0)] });
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(free, freeUnit, 1, 500)] });
        var today = DateOnly.FromDateTime(DateTime.Today);
        var rows = await Svc<ReportService>().Profit(ProfitBy.Product, today, today);
        Assert.Null(rows.Single(r => r.Key == "Freebie").MarginPercent);
        Assert.Single(await Svc<ReportService>().Documents(DocumentType.Sale, today, today));
    }

    [Fact]
    public async Task Cashier_cannot_see_cost_or_profit()
    {
        var (item, unit, _) = await Product("Bag", retail: 2_000);
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 5, 1_200)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 2_000)] });
        await SignInAs(RoleCodes.Cashier, "cash");
        Assert.Equal(0m, (await Docs.Get(sale))!.Lines[0].UnitCost);
        var today = DateOnly.FromDateTime(DateTime.Today);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Svc<ReportService>().Profit(ProfitBy.Invoice, today, today));
    }

    [Fact]
    public async Task A_product_with_posted_lines_cannot_be_deleted()
    {
        var (item, unit, _) = await Product("Kept");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(item, unit, 1, 10)] });
        Assert.Equal(ResultCode.InUse, (await Svc<ProductDataServices>().Delete(item)).Code);
    }

    [Fact]
    public async Task Three_day_cycle_of_purchase_sale_return_and_reversal_keeps_the_books()
    {
        var (item, unit, _) = await Product("Cycle");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var purchase = await Posted(new Document { Type = DocumentType.Purchase, Date = today.AddDays(-2), AccountId = Supplier, WarehouseId = MainWh,
            Lines = [Line(item, unit, 10, 800)] });
        await Posted(new Document { Type = DocumentType.Purchase, Date = today.AddDays(-2), AccountId = Supplier, WarehouseId = MainWh,
            Lines = [Line(item, unit, 10, 1_100)] });                // average 950
        var sale = await Posted(new Document { Type = DocumentType.Sale, Date = today.AddDays(-1), AccountId = Customer, WarehouseId = MainWh,
            HeaderDiscount = 300, Lines = [Line(item, unit, 6, 1_500)] });
        var sl = (await Docs.Get(sale))!.Lines[0];
        Assert.Equal(950m, sl.UnitCost);
        await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = item, UnitId = unit, Quantity = 2, Price = 1_500, SourceLineId = sl.Id, ToDamaged = true }] });
        Assert.Equal(2m, (await Stock(item, DamagedWh)).Qty);
        var pl = (await Docs.Get(purchase))!.Lines[0];
        await Posted(new Document { Type = DocumentType.PurchaseReturn, AccountId = Supplier, WarehouseId = MainWh, SourceDocumentId = purchase,
            Lines = [new DocumentLine { ProductId = item, UnitId = unit, Quantity = 4, SourceLineId = pl.Id }] });
        await Posted(new Document { Type = DocumentType.StockAdjustment, WarehouseId = MainWh, Lines = [Line(item, unit, -1)] });
        await Posted(new Document { Type = DocumentType.StockAdjustment, WarehouseId = MainWh, Lines = [Line(item, unit, 2)] });
        Assert.Equal(11m, (await Stock(item, MainWh)).Qty);   // 20 − 6 − 4 − 1 + 2
    }
}
