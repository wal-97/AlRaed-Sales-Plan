using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Posting;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>Batches and expiry: FEFO, expired excluded, returns back to the batches they left, transfers and reversals.</summary>
public class BatchTests : BooksTest
{
    private async Task<(int Product, int Unit)> Milk()
    {
        var (p, u, _) = await Product("Milk", batches: true);
        var today = DateOnly.FromDateTime(DateTime.Today);
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines =
        [
            new DocumentLine { ProductId = p, UnitId = u, Quantity = 5, Price = 1_000, BatchNo = "LATE", ExpiryDate = today.AddMonths(6) },
            new DocumentLine { ProductId = p, UnitId = u, Quantity = 3, Price = 1_000, BatchNo = "SOON", ExpiryDate = today.AddMonths(1) },
            new DocumentLine { ProductId = p, UnitId = u, Quantity = 4, Price = 1_000, BatchNo = "EXPIRED", ExpiryDate = today.AddDays(-1) },
        ] });
        return (p, u);
    }

    private async Task<decimal> BatchQty(string batchNo, int warehouse)
    {
        await using var db = Factory.Create();
        return await db.BatchBalances.Where(b => b.WarehouseId == warehouse)
            .Join(db.StockBatches.Where(s => s.BatchNo == batchNo), b => b.BatchId, s => s.Id, (b, s) => b.Quantity).SumAsync(q => (decimal?)q) ?? 0;
    }

    [Fact]
    public async Task Sale_takes_the_nearest_expiry_first_skips_expired_and_the_return_goes_back_to_its_batches()
    {
        var (p, u) = await Milk();
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 4, 1_500)] });
        Assert.Equal(0m, await BatchQty("SOON", MainWh));     // 3 from SOON first
        Assert.Equal(4m, await BatchQty("LATE", MainWh));     // then 1 from LATE
        Assert.Equal(4m, await BatchQty("EXPIRED", MainWh));  // never chosen automatically

        // Selling more than the non-expired quantity is refused even though expired stock exists.
        var tooMuch = await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 5, 1_500)] });
        Assert.Equal("Err_InsufficientStock", (await Docs.Post(tooMuch.Value)).Detail);

        // The return of the split line goes back to the earliest batch it left.
        var line = (await Docs.Get(sale))!.Lines[0].Id;
        await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 2, SourceLineId = line }] });
        Assert.Equal(2m, await BatchQty("SOON", MainWh));
    }

    [Fact]
    public async Task Unlinked_batch_tracked_return_requires_a_batch_number()
    {
        var (p, u) = await Milk();
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 1, 1_500)] });

        var missingBatch = await Docs.SaveDraft(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh,
            Lines = [Line(p, u, 1, 1_500)] });
        Assert.True(missingBatch.IsOk, missingBatch.ToString());
        Assert.Equal("Err_BatchRequired", (await Docs.Post(missingBatch.Value)).Detail);

        await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh,
            Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 1, Price = 1_500, BatchNo = "MANUAL-RETURN" }] });
        Assert.Equal(1m, await BatchQty("MANUAL-RETURN", MainWh));
    }

    [Fact]
    public async Task Transfer_damage_and_reversal_keep_batches_with_their_product()
    {
        var (p, u) = await Milk();
        var b = (await Svc<WarehouseDataServices>().Save(new Warehouse { Name = "Shop 2", Kind = WarehouseKind.Sellable })).Value;
        var transfer = await Posted(new Document { Type = DocumentType.Transfer, WarehouseId = MainWh, TargetWarehouseId = b, Lines = [Line(p, u, 2)] });
        Assert.Equal(2m, await BatchQty("SOON", b));
        await Posted(new Document { Type = DocumentType.Damage, WarehouseId = b, Lines = [Line(p, u, 1)] });
        Assert.Equal(1m, await BatchQty("SOON", DamagedWh));
        // One unit of the transfer is already gone from the target, so reversing it is refused and nothing moves.
        var rev = await Docs.Reverse(transfer, "wrong store");
        Assert.False(rev.IsOk);
        Assert.StartsWith("Err_Insufficient", rev.Detail);
        Assert.Equal(1m, await BatchQty("SOON", b));
        await AssertBooks();
    }
}

public class ReturnAndReportTests : BooksTest
{
    [Fact]
    public async Task Return_item_lookup_finds_stocked_products_without_a_customer_sale()
    {
        var (p, u, _) = await Product("Return lookup", retail: 1_500);
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 3, 1_000)] });

        var result = Assert.Single(await Svc<ProductDataServices>().SearchSaleReturnItems("R", MainWh, Currency.IQD, PriceLevel.Retail));
        Assert.Equal(p, result.Product.Id);
        Assert.Equal(3m, result.Quantity);
        Assert.Equal(1_500m, result.SalePrice);
    }

    [Fact]
    public async Task Three_partial_returns_of_a_line_leave_the_invoice_at_exactly_zero()
    {
        var (p, u, _) = await Product("Thirds");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 3, 1)] });
        // 3 units, header discount leaves a net of 10 → 3.3333 per unit
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, HeaderDiscount = 5, Lines = [Line(p, u, 3, 5)] });
        var line = (await Docs.Get(sale))!.Lines[0].Id;
        for (var i = 0; i < 3; i++)
            await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
                Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 1, Price = i == 2 ? 3.3334m : 3.3333m, SourceLineId = line }] });
        Assert.Equal(0m, (await Docs.List(DocumentType.Sale)).Single(r => r.Id == sale).Remaining);
        Assert.Equal(0m, await Balance(Customer));
    }

    [Fact]
    public async Task Sale_return_without_source_uses_current_average_cost_and_reduces_sales_and_customer_balance()
    {
        var (p, u, _) = await Product("Unlinked return");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 5, 1_000)] });
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh,
            Lines = [Line(p, u, 2, 5_000)] });
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh,
            Lines = [Line(p, u, 3, 3_000)] });

        var returnId = await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh,
            Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 1, Price = 6_000, LineDiscount = 1_000 }] });
        var saleReturn = (await Docs.Get(returnId))!;
        Assert.Null(saleReturn.SourceDocumentId);
        Assert.Equal(2_000m, saleReturn.Lines.Single().UnitCost);
        Assert.Equal(5_000m, saleReturn.LinesNet);
        Assert.Equal((7m, 14_000m), await Stock(p));
        Assert.Equal(5_000m, await Balance(Customer));
        Assert.Equal(-5_000m, await SysBalance(SystemAccounts.Sales));

        var today = DateOnly.FromDateTime(DateTime.Today);
        var profit = Assert.Single(await Svc<ReportService>().Profit(ProfitBy.Product, today, today));
        Assert.Equal(10_000m, profit.Sales);
        Assert.Equal(5_000m, profit.Returns);
        Assert.Equal(5_000m, profit.NetSales);
        Assert.Equal(0m, profit.Cost);
        Assert.Equal(5_000m, profit.Profit);
    }

    [Fact]
    public async Task Three_partial_cash_returns_post_with_their_exact_refund()
    {
        var (p, u, _) = await Product("Cash thirds");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 3, 1)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, CashBoxId = CashBox,
            HeaderDiscount = 5, Paid = 10, Lines = [Line(p, u, 3, 5)] });
        var line = (await Docs.Get(sale))!.Lines[0].Id;
        foreach (var refund in new[] { 3.3333m, 3.3333m, 3.3334m })
        {
            var draft = await Docs.SaveDraft(new Document { Type = DocumentType.SaleReturn, AccountId = CashCustomer, WarehouseId = MainWh,
                SourceDocumentId = sale, CashBoxId = CashBox, Paid = refund,
                Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 1, Price = refund, SourceLineId = line }] });
            Assert.True(draft.IsOk, draft.ToString());
            Assert.Equal(refund, (await Docs.Get(draft.Value))!.Lines[0].NetAmount); // the draft already shows the final amount
            var posted = await Docs.Post(draft.Value);
            Assert.True(posted.IsOk, posted.ToString());
            await AssertBooks();
        }
        Assert.Equal(0m, await Balance(CashCustomer));
    }

    [Fact]
    public async Task A_return_may_exceed_the_selected_sale_quantity_without_being_blocked()
    {
        var (p, u, _) = await Product("Twice");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 10, 1)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 10, 2)] });
        var line = (await Docs.Get(sale))!.Lines[0].Id;
        var r = await Docs.SaveDraft(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 6, Price = 2, SourceLineId = line },
                     new DocumentLine { ProductId = p, UnitId = u, Quantity = 6, Price = 2, SourceLineId = line }] });
        Assert.True(r.IsOk, r.ToString());
        Assert.True((await Docs.Post(r.Value)).IsOk);
        Assert.Equal(12m, (await Stock(p)).Qty);
    }

    [Fact]
    public async Task Profit_by_invoice_groups_a_return_under_its_sale_number()
    {
        var (p, u, _) = await Product("Grouped");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 5, 100)] });
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 1, 200)] });  // sale #1
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 2, 300)] }); // sale #2
        var line = (await Docs.Get(sale))!.Lines[0].Id;
        // Return #1 belongs to sale #2: keyed by its own number it would land on sale #1's row.
        await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 1, Price = 300, SourceLineId = line }] });
        var today = DateOnly.FromDateTime(DateTime.Today);
        var rows = await Svc<ReportService>().Profit(ProfitBy.Invoice, today, today);
        Assert.Equal(2, rows.Count);
        var second = Assert.Single(rows, r => r.Key.Contains('2'));
        Assert.Equal(600m, second.Sales);
        Assert.Equal(300m, second.Returns);
        Assert.Equal(300m, second.NetSales);
        var first = Assert.Single(rows, r => r.Key.Contains('1'));
        Assert.Equal(0m, first.Returns);
        Assert.Equal(200m, first.NetSales);
    }

    [Fact]
    public async Task A_reversed_sale_cancels_out_under_its_own_company_and_is_not_a_losing_sale()
    {
        var company = (await Svc<CompanyDataServices>().Save(new Company { Name = "Acme" })).Value;
        var id = (await Svc<ProductDataServices>().Save(new Product { Name = "Branded", CompanyId = company,
            Units = [new ProductUnit { Name = "piece", Factor = 1, IsBase = true }] })).Value;
        var unit = (await Svc<ProductDataServices>().Get(id))!.Units[0].Id;
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(id, unit, 2, 100)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(id, unit, 1, 80)] });
        Assert.True((await Docs.Reverse(sale, "wrong price")).IsOk);

        var today = DateOnly.FromDateTime(DateTime.Today);
        var row = Assert.Single(await Svc<ReportService>().Profit(ProfitBy.Company, today, today));
        Assert.Equal("Acme", row.Key);
        Assert.Equal(0m, row.NetSales);
        Assert.Equal(0m, row.Cost);
        Assert.Empty(await Svc<ReportService>().LosingSales(today, today)); // a cancelled sale is not a loss, nor is its reversal
    }

    [Fact]
    public async Task Service_lines_are_refused_in_purchases()
    {
        var id = (await Svc<ProductDataServices>().Save(new Product
        {
            Name = "Delivery", Kind = ProductKind.Service, Units = [new ProductUnit { Name = "trip", Factor = 1, IsBase = true }],
        })).Value;
        var unit = (await Svc<ProductDataServices>().Get(id))!.Units[0].Id;
        var r = await Docs.SaveDraft(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(id, unit, 1, 5_000)] });
        Assert.Equal("Err_ServiceNoStock", r.Detail);
    }

    [Fact]
    public async Task A_product_turned_into_a_service_after_the_draft_is_refused_at_posting()
    {
        var (p, u, _) = await Product("Became service");
        var draft = (await Docs.SaveDraft(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(p, u, 2, 1_000)] })).Value;
        var card = (await Svc<ProductDataServices>().Get(p))!;
        card.Kind = ProductKind.Service;
        Assert.True((await Svc<ProductDataServices>().Save(card)).IsOk);
        Assert.Equal("Err_ServiceNoStock", (await Docs.Post(draft)).Detail);
        Assert.Equal(0m, (await Stock(p)).Qty);
        Assert.Equal(0m, await Balance(Supplier));
        await AssertBooks();
    }

    [Fact]
    public async Task Posted_documents_cannot_be_edited_or_deleted()
    {
        var (p, u, _) = await Product("Fixed");
        var id = await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 1, 10)] });
        var doc = (await Docs.Get(id))!;
        Assert.Equal("Err_PostedReadOnly", (await Docs.SaveDraft(new Document { Id = id, Type = DocumentType.OpeningStock, WarehouseId = MainWh,
            Lines = [Line(p, u, 2, 10)] })).Detail);
        Assert.Equal("Err_PostedReadOnly", (await Docs.DeleteDraft(id)).Detail);
        Assert.Equal(1m, (await Stock(p)).Qty);
        Assert.Equal(doc.Number, (await Docs.Get(id))!.Number);
    }
}

public class InstallmentEdgeTests : BooksTest
{
    [Fact]
    public void A_schedule_never_has_a_due_of_zero_or_less_and_dollars_are_not_rounded_to_250()
    {
        var s = Calc.Schedule(1_875, 5, new DateOnly(2026, 1, 15), Calc.InstallmentStep(Currency.IQD));
        Assert.All(s, x => Assert.True(x.Amount > 0));
        Assert.Equal(1_875m, s.Sum(x => x.Amount));
        var usd = Calc.Schedule(100, 3, new DateOnly(2026, 1, 15), Calc.InstallmentStep(Currency.USD));
        Assert.Equal(33m, usd[0].Amount);
        Assert.Equal(34m, usd[2].Amount);
    }

    [Fact]
    public async Task Reversing_a_return_on_an_unpaid_plan_rebuilds_the_plan()
    {
        var (p, u, _) = await Product("Washer");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 2, 40_000)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 2, 60_000)] });
        Assert.True((await Svc<InstallmentService>().CreatePlan(sale, 4, DateOnly.FromDateTime(DateTime.Today).AddMonths(1), null)).IsOk);
        var line = (await Docs.Get(sale))!.Lines[0].Id;
        var ret = await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 1, Price = 60_000, SourceLineId = line }] });
        Assert.Equal(60_000m, (await Svc<InstallmentService>().Dues(saleId: sale)).Sum(d => d.Remaining)); // rebuilt from the new remaining
        Assert.True((await Docs.Reverse(ret, "returned by mistake")).IsOk);
        await AssertBooks();
        Assert.Equal(120_000m, (await Svc<InstallmentService>().Dues(saleId: sale)).Sum(d => d.Remaining));
    }

    [Fact]
    public async Task Reversing_a_return_is_refused_once_the_plan_has_payments()
    {
        var (p, u, _) = await Product("Fridge");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 2, 40_000)] });
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 2, 60_000)] });
        Assert.True((await Svc<InstallmentService>().CreatePlan(sale, 4, DateOnly.FromDateTime(DateTime.Today).AddMonths(1), null)).IsOk);
        var line = (await Docs.Get(sale))!.Lines[0].Id;
        var ret = await Posted(new Document { Type = DocumentType.SaleReturn, AccountId = Customer, WarehouseId = MainWh, SourceDocumentId = sale,
            Lines = [new DocumentLine { ProductId = p, UnitId = u, Quantity = 1, Price = 60_000, SourceLineId = line }] });
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 10_000,
            Applications = [new PaymentApplication { DocumentId = sale, Amount = 10_000 }] });
        var r = await Docs.Reverse(ret, "returned by mistake");
        Assert.Equal("Err_PlanHasPayments", r.Detail);
        await AssertBooks();
        Assert.Equal(50_000m, (await Svc<InstallmentService>().Dues(saleId: sale)).Sum(d => d.Remaining));
    }
}

public class OpenInvoiceTests : BooksTest
{
    [Fact]
    public async Task Unallocated_payments_settle_the_oldest_invoices_so_a_settled_account_lists_none()
    {
        var (p, u, _) = await Product("Heater");
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 5, 10_000)] });
        var first = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 1, 50_000)] });
        var second = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Lines = [Line(p, u, 1, 30_000)] });
        Assert.Equal([(first, 50_000m), (second, 30_000m)],
            (await Docs.OpenInvoices(Customer, Currency.IQD, DocumentType.Sale)).Select(r => (r.Id, r.Remaining)));

        // A receipt with no allocation pays the oldest first: only part of the newest is still owed.
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 60_000 });
        Assert.Equal([(second, 20_000m)], (await Docs.OpenInvoices(Customer, Currency.IQD, DocumentType.Sale)).Select(r => (r.Id, r.Remaining)));

        // Settled in the books: nothing to allocate, although no voucher names the invoices.
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 20_000 });
        Assert.Empty(await Docs.OpenInvoices(Customer, Currency.IQD, DocumentType.Sale));
        Assert.Equal(0m, await Balance(Customer));
        await AssertBooks();
    }

    [Fact]
    public async Task A_supplier_paid_without_allocation_lists_no_open_purchase()
    {
        var (p, u, _) = await Product("Cable");
        var purchase = await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(p, u, 4, 5_000)] });
        Assert.Equal([(purchase, 20_000m)], (await Docs.OpenInvoices(Supplier, Currency.IQD, DocumentType.Purchase)).Select(r => (r.Id, r.Remaining)));
        await Posted(new Document { Type = DocumentType.Payment, AccountId = Supplier, CashBoxId = CashBox, Amount = 20_000 });
        Assert.Empty(await Docs.OpenInvoices(Supplier, Currency.IQD, DocumentType.Purchase));
        await AssertBooks();
    }
}

public class CashierAndPermissionTests : BooksTest
{
    [Fact]
    public async Task A_cashier_bound_to_a_cash_box_cannot_save_or_post_on_another()
    {
        var other = (await Svc<AccountDataServices>().Save(new Account { Name = "Other box", Kind = AccountKind.CashBox })).Value;
        var (p, u, _) = await Product("Gum", retail: 250);
        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = MainWh, Lines = [Line(p, u, 10, 100)] });
        // A draft prepared by the admin on the other box.
        var draft = (await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh,
            CashBoxId = other, Paid = 250, Lines = [Line(p, u, 1, 250)] })).Value;

        await using (var db = Factory.Create())
        {
            var role = await db.Roles.Where(r => r.SystemCode == RoleCodes.Cashier).Select(r => r.Id).SingleAsync();
            Assert.True((await Svc<UserDataServices>().Save(new UserEdit(0, "Cashier", "cashier", role, true, "Passw0rd!", CashBox))).IsOk);
        }
        Assert.True((await Svc<UserDataServices>().SignIn("cashier", "Passw0rd!")).IsOk);
        Assert.Equal(CashBox, Ctx.CashBoxId);

        var mine = await Docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh,
            CashBoxId = other, Paid = 250, Lines = [Line(p, u, 1, 250)] });
        Assert.Equal("Err_OwnCashBoxOnly", mine.Detail);
        Assert.Equal("Err_OwnCashBoxOnly", (await Docs.Post(draft)).Detail);
    }

    [Fact]
    public async Task A_bound_cashier_cannot_draw_on_a_colleagues_cash_box_through_a_voucher_account()
    {
        var colleague = (await Svc<AccountDataServices>().Save(new Account { Name = "Colleague box", Kind = AccountKind.CashBox })).Value;
        await using (var db = Factory.Create())
        {
            var role = await db.Roles.Where(r => r.SystemCode == RoleCodes.Cashier).Select(r => r.Id).SingleAsync();
            Assert.True((await Svc<UserDataServices>().Save(new UserEdit(0, "Cashier", "cashier", role, true, "Passw0rd!", CashBox))).IsOk);
        }
        Assert.True((await Svc<UserDataServices>().SignIn("cashier", "Passw0rd!")).IsOk);
        // Own box as the cash box, the colleague's box as the account: cash would move out of the colleague's box.
        var r = await Docs.SaveDraft(new Document { Type = DocumentType.Receipt, AccountId = colleague, CashBoxId = CashBox, Amount = 1_000 });
        Assert.Equal("Err_OwnCashBoxOnly", r.Detail);
        // A receipt from a customer into their own box is fine.
        var ok = await Docs.SaveDraft(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 1_000 });
        Assert.True(ok.IsOk, ok.ToString());
    }

    [Fact]
    public async Task A_bound_accountant_cannot_reverse_a_voucher_on_a_colleagues_cash_box()
    {
        var colleague = (await Svc<AccountDataServices>().Save(new Account { Name = "Colleague box", Kind = AccountKind.CashBox })).Value;
        var receipt = await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = colleague, Amount = 1_000 });
        await using (var db = Factory.Create())
        {
            var role = await db.Roles.Where(r => r.SystemCode == RoleCodes.Accountant).Select(r => r.Id).SingleAsync();
            Assert.True((await Svc<UserDataServices>().Save(new UserEdit(0, "Acc", "acc", role, true, "Passw0rd!", CashBox))).IsOk);
        }
        Assert.True((await Svc<UserDataServices>().SignIn("acc", "Passw0rd!")).IsOk);
        Assert.Equal("Err_OwnCashBoxOnly", (await Docs.Reverse(receipt, "not mine")).Detail);
        Assert.Equal(1_000m, await Balance(colleague));
    }

    [Fact]
    public async Task Cash_box_binding_is_kept_when_the_box_is_deactivated_and_cannot_be_removed_by_its_holder()
    {
        var users = Svc<UserDataServices>();
        int role, id;
        await using (var db = Factory.Create())
            role = await db.Roles.Where(r => r.SystemCode == RoleCodes.Accountant).Select(r => r.Id).SingleAsync();
        id = (await users.Save(new UserEdit(0, "Acc", "acc", role, true, "Passw0rd!", CashBox))).Value;

        // The administrator deactivates the box, then edits the user's password keeping the binding.
        var box = (await Svc<AccountDataServices>().List(AccountKind.CashBox)).Single(a => a.Id == CashBox);
        box.IsActive = false;
        Assert.True((await Svc<AccountDataServices>().Save(box)).IsOk);
        Assert.True((await users.Save(new UserEdit(id, "Acc", "acc", role, true, "N3wPassw0rd!", CashBox))).IsOk);
        // But a new binding to an inactive box is refused.
        Assert.Equal("Err_CashBoxRequired", (await users.Save(new UserEdit(0, "Other", "other", role, true, "Passw0rd!", CashBox))).Detail);

        // A user with Users.Manage cannot lift their own binding.
        await using (var db = Factory.Create())
        {
            db.RolePermissions.Add(new RolePermission { RoleId = role, PermissionKey = Permissions.UsersManage });
            await db.SaveChangesAsync();
        }
        Assert.True((await users.SignIn("acc", "N3wPassw0rd!")).IsOk);
        Assert.Equal("Err_AdminOnly", (await users.Save(new UserEdit(id, "Acc", "acc", role, true, null, null))).Detail);
        Assert.Equal(CashBox, Ctx.CashBoxId);
        // Nor create an unbound account in the same role to sign in with.
        Assert.Equal("Err_AdminOnly", (await users.Save(new UserEdit(0, "Free", "free", role, true, "Passw0rd!", null))).Detail);
    }

    [Fact]
    public async Task Holding_the_sales_permission_does_not_allow_a_purchase()
    {
        var (p, u, _) = await Product("Nail");
        var draft = (await Docs.SaveDraft(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(p, u, 1, 10)] })).Value;
        await SignInAs(RoleCodes.Cashier, "cash1");
        var ex = await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            Docs.SaveDraft(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(p, u, 1, 10)] }));
        Assert.Equal(Permissions.PurchasesPost, ex.Permission);
        ex = await Assert.ThrowsAsync<PermissionDeniedException>(() => Docs.Post(draft));
        Assert.Equal(Permissions.PurchasesPost, ex.Permission);
        Assert.Equal(0m, (await Stock(p)).Qty);
    }
}
