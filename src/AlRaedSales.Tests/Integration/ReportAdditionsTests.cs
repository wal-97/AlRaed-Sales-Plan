using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>The stock alerts report, the cash box day report, transfer rows in the vouchers log, and the store profile.</summary>
public class ReportAdditionsTests : BooksTest
{
    private ReportService Reports => Svc<ReportService>();
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    private async Task Purchase(int product, int unit, decimal qty, decimal price = 1_000, decimal paid = 0) =>
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox, Paid = paid,
            Lines = [Line(product, unit, qty, price)] });

    private async Task Sale(int product, int unit, decimal qty, decimal price = 1_500) =>
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            PriceLevel = PriceLevel.Retail, Lines = [Line(product, unit, qty, price)] });

    private async Task Alerts(int product, Action<Product> set)
    {
        await using var db = Factory.Create();
        var p = await db.Products.SingleAsync(x => x.Id == product);
        set(p);
        await db.SaveChangesAsync();
    }

    private async Task<int> DatedSale(int product, int unit, decimal qty, int daysAgo) =>
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, Date = Today.AddDays(-daysAgo),
            PriceLevel = PriceLevel.Retail, Lines = [Line(product, unit, qty, 10_000)] });

    [Fact]
    public async Task Debt_aging_puts_the_balance_on_the_newest_debts_by_their_age()
    {
        var (item, unit, _) = await Product("Aged item");
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox,
            Date = Today.AddDays(-120), Paid = 100_000, Lines = [Line(item, unit, 100, 1_000)] }); // owes the supplier nothing
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, CashBoxId = CashBox,
            Date = Today.AddDays(-70), Paid = 10_000, Lines = [Line(item, unit, 70, 1_000)] }); // owes 60,000, 70 days old
        await DatedSale(item, unit, 10, 100); // 100,000
        await DatedSale(item, unit, 5, 45);   //  50,000
        await DatedSale(item, unit, 2, 5);    //  20,000
        var wrong = await DatedSale(item, unit, 3, 2);
        Assert.True((await Svc<DocumentService>().Reverse(wrong, "wrong customer", Guid.NewGuid().ToString("N"))).IsOk);
        await AssertBooks();
        // 110,000 received settles the oldest: 100,000 of the first sale and 10,000 of the second.
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 110_000 });

        var rows = await Reports.DebtAging(Today);
        var customer = Assert.Single(rows, r => r.AccountId == Customer);
        Assert.Equal((60_000m, 20_000m, 40_000m, 0m, 0m, 45), (customer.Balance, customer.Days0To30, customer.Days31To60,
            customer.Days61To90, customer.Over90, customer.OldestDays));
        var supplier = Assert.Single(rows, r => r.AccountId == Supplier);
        Assert.Equal((60_000m, 0m, 0m, 60_000m, 0m, 70), (supplier.Balance, supplier.Days0To30, supplier.Days31To60,
            supplier.Days61To90, supplier.Over90, supplier.OldestDays));

        // A month on, the same debts have aged into the next buckets.
        var later = Assert.Single(await Reports.DebtAging(Today.AddDays(30)), r => r.AccountId == Customer);
        Assert.Equal((0m, 20_000m, 40_000m, 0m), (later.Days0To30, later.Days31To60, later.Days61To90, later.Over90));
    }

    [Fact]
    public async Task Sales_reports_and_the_home_figures_net_the_reversals()
    {
        var (a, aUnit, _) = await Product("Fast item");
        var (b, bUnit, _) = await Product("Slow item");
        var (idle, idleUnit, _) = await Product("Idle item");
        await Purchase(a, aUnit, 100);
        await Purchase(b, bUnit, 100);
        await Purchase(idle, idleUnit, 7);
        var before = await Reports.Dashboard();

        await Sale(a, aUnit, 10);   // 15,000
        await Sale(b, bUnit, 4);    //  6,000
        await Sale(a, aUnit, 3);    //  4,500
        var wrong = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh,
            PriceLevel = PriceLevel.Retail, Lines = [Line(b, bUnit, 1, 1_500)] });
        Assert.True((await Svc<DocumentService>().Reverse(wrong, "wrong item", Guid.NewGuid().ToString("N"))).IsOk);
        await AssertBooks();

        var byProduct = await Reports.Sales(SalesBy.Product, Today, Today);
        var fast = Assert.Single(byProduct, r => r.Key == "Fast item");
        Assert.Equal((2, 13m, 19_500m, 0m, 19_500m), (fast.Invoices, fast.Quantity, fast.Sales, fast.Returns, fast.Net));
        var slow = Assert.Single(byProduct, r => r.Key == "Slow item");
        Assert.Equal((1, 4m, 7_500m, 1_500m, 6_000m), (slow.Invoices, slow.Quantity, slow.Sales, slow.Returns, slow.Net));
        Assert.Equal("Fast item", byProduct[0].Key); // the highest net first

        var byUser = Assert.Single(await Reports.Sales(SalesBy.User, Today, Today));
        Assert.Equal((3, 25_500m), (byUser.Invoices, byUser.Net));
        Assert.False(string.IsNullOrEmpty(byUser.Key));
        var byDay = Assert.Single(await Reports.Sales(SalesBy.Day, Today, Today));
        Assert.Equal(Today.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture), byDay.Key);

        var best = await Reports.BestSellers(Today, Today);
        Assert.Equal([(1, "Fast item", 13m), (2, "Slow item", 4m)], best.Select(r => (r.Rank, r.Product, r.Quantity)));

        var after = await Reports.Dashboard();
        Assert.Equal(25_500m, after.SalesToday - before.SalesToday);
        Assert.Equal(3, after.InvoicesToday - before.InvoicesToday);
        Assert.Equal(25_500m - 17 * 1_000m, after.ProfitMonth - before.ProfitMonth);
        Assert.Equal(25_500m, after.CustomersIqd - before.CustomersIqd);
        Assert.True(after.SuppliersIqd >= 207_000m);

        // Never sold: stagnant since it came in. Sold today: stagnant only for a date after today.
        var stagnant = await Reports.Stagnant(Today);
        var idleRow = Assert.Single(stagnant, r => r.ProductId == idle);
        Assert.Equal((7m, 7_000m, (DateOnly?)null, (int?)0), (idleRow.Quantity, idleRow.Value, idleRow.LastSale, idleRow.Days));
        Assert.DoesNotContain(stagnant, r => r.ProductId == a);
        Assert.Contains(await Reports.Stagnant(Today.AddDays(1)), r => r.ProductId == a && r.LastSale == Today);
    }

    [Fact]
    public async Task Stock_alerts_follow_the_limits_on_the_card()
    {
        var (low, lowUnit, _) = await Product("Low item");
        var (high, highUnit, _) = await Product("High item");
        var (quiet, _, _) = await Product("No alerts");
        await Purchase(low, lowUnit, 5);
        await Purchase(high, highUnit, 50);
        await Alerts(low, p =>
        {
            p.MinimumQuantityAlertEnabled = true; p.MinimumQuantityAlertValue = 5;   // 5 <= 5: alert
            p.SafetyStockAlertEnabled = true; p.SafetyStockAlertValue = 2;           // 3 > 2: no alert
            p.MonthlySalesTargetEnabled = true; p.MonthlySalesTargetValue = 3;
        });
        await Alerts(high, p => { p.MaximumQuantityAlertEnabled = true; p.MaximumQuantityAlertValue = 40; });
        await Sale(low, lowUnit, 2);

        var rows = await Reports.StockAlerts();
        Assert.DoesNotContain(rows, r => r.ProductId == quiet);
        var min = Assert.Single(rows, r => r.ProductId == low && r.Alert == StockAlertKind.BelowMinimum);
        Assert.Equal((3m, 5m), (min.Current, min.Limit));
        Assert.DoesNotContain(rows, r => r.ProductId == low && r.Alert == StockAlertKind.BelowSafety);
        var target = Assert.Single(rows, r => r.ProductId == low && r.Alert == StockAlertKind.BelowSalesTarget);
        Assert.Equal((2m, 3m), (target.Current, target.Limit));
        var max = Assert.Single(rows, r => r.ProductId == high && r.Alert == StockAlertKind.AboveMaximum);
        Assert.Equal((50m, 40m), (max.Current, max.Limit));

        // Selling one more meets the target.
        await Sale(low, lowUnit, 1);
        Assert.DoesNotContain(await Reports.StockAlerts(), r => r.ProductId == low && r.Alert == StockAlertKind.BelowSalesTarget);
    }

    [Fact]
    public async Task Stagnant_and_expiry_alerts_count_days_from_the_given_day()
    {
        var (item, unit, _) = await Product("Slow item");
        await Purchase(item, unit, 10);
        await Alerts(item, p =>
        {
            p.StagnationAlertEnabled = true; p.StagnationAlertDays = 30;
            p.ExpiryEnabled = true; p.ExpiryMode = ExpiryMode.Single; p.ExpiryAlertDays = 10; p.SingleExpiryDate = Today.AddDays(40);
        });

        Assert.Empty(await Reports.StockAlerts(Today));
        var later = await Reports.StockAlerts(Today.AddDays(35));
        var stagnant = Assert.Single(later, r => r.Alert == StockAlertKind.Stagnant);
        Assert.Equal((35m, 30m), (stagnant.Current, stagnant.Limit));
        var soon = Assert.Single(later, r => r.Alert == StockAlertKind.ExpiringSoon);
        Assert.Equal(Today.AddDays(40), soon.ExpiryDate);
        Assert.Equal(10m, soon.Current);
        Assert.Contains(await Reports.StockAlerts(Today.AddDays(41)), r => r.Alert == StockAlertKind.Expired);

        // A sale restarts the stagnation count.
        await Sale(item, unit, 1);
        Assert.DoesNotContain(await Reports.StockAlerts(Today.AddDays(29)), r => r.Alert == StockAlertKind.Stagnant);
    }

    [Fact]
    public async Task Cash_box_day_gives_opening_in_out_and_closing()
    {
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Amount = 100_000, Date = Today.AddDays(-1) });
        var (item, unit, _) = await Product("Box item");
        await Purchase(item, unit, 10, 2_000, paid: 20_000);           // pays 20,000 from the box
        await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            Paid = 6_000, PriceLevel = PriceLevel.Retail, Lines = [Line(item, unit, 3, 3_000)] });

        var row = Assert.Single(await Reports.CashBoxDay(Today, Today), r => r.CashBoxId == CashBox && r.Currency == Currency.IQD);
        Assert.Equal(100_000m, row.Opening);
        Assert.Equal(6_000m, row.In);
        Assert.Equal(20_000m, row.Out);
        Assert.Equal(86_000m, row.Closing);
        Assert.Equal(await Balance(CashBox), row.Closing);

        var before = Assert.Single(await Reports.CashBoxDay(Today.AddDays(-1), Today.AddDays(-1)), r => r.CashBoxId == CashBox);
        Assert.Equal((0m, 100_000m, 100_000m), (before.Opening, before.In, before.Closing));
    }

    [Fact]
    public async Task Transfer_shows_one_row_per_currency_in_the_log()
    {
        Assert.True((await Svc<ExchangeRateDataServices>().Save(new ExchangeRate { Date = Today, UsdToIqd = 1_300 })).IsOk);
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Amount = 50_000 });
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Currency = Currency.USD, Amount = 100 });
        await Posted(new Document { Type = DocumentType.AccountTransfer, AccountId = CashBox, TargetAccountId = Customer, Amount = 10_000, UsdAmount = 30 });

        var rows = await Reports.Documents(DocumentType.AccountTransfer, Today, Today);
        Assert.Equal(2, rows.Count);
        Assert.Equal(10_000m, Assert.Single(rows, r => r.Currency == Currency.IQD).Net);
        Assert.Equal(30m, Assert.Single(rows, r => r.Currency == Currency.USD).Net);
    }

    [Fact]
    public async Task Audit_log_names_the_user_the_action_and_the_document()
    {
        var (item, unit, _) = await Product("Audited", retail: 1_500);
        await Purchase(item, unit, 10);
        var sale = await Posted(new Document { Type = DocumentType.Sale, AccountId = Customer, WarehouseId = MainWh, CashBoxId = CashBox,
            PriceLevel = PriceLevel.Retail, Lines = [Line(item, unit, 1, 1_400)] });
        Assert.True((await Docs.Reverse(sale, "wrong price", Guid.NewGuid().ToString("N"))).IsOk);

        var rows = await Reports.Audit(Today, Today);
        Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(r.User)));
        var price = Assert.Single(rows, r => r.Action == AuditAction.PriceChange);
        Assert.Equal(("Audited", DocumentType.Sale), (price.Product, price.Type));
        Assert.Equal(("1,500", "1,400"), (price.Before, price.After));
        var reverse = Assert.Single(rows, r => r.Action == AuditAction.Reverse);
        Assert.Equal(("wrong price", DocumentType.Sale), (reverse.Reason, reverse.Type));
        Assert.Null(reverse.Before);
        Assert.Contains(rows, r => r.Action == AuditAction.Post && r.Type == DocumentType.Purchase && r.Before == null && r.After == null);

        Assert.Equal(rows.Count, (await Reports.Audit(Today, Today, Ctx.UserId)).Count);
        Assert.Empty(await Reports.Audit(Today, Today, Ctx.UserId + 1_000));
    }

    [Fact]
    public async Task Audit_log_records_definition_changes_with_their_fields()
    {
        var products = Svc<ProductDataServices>();
        var (item, _, _) = await Product("Logged item", retail: 1_000);
        var card = (await products.Get(item))!;
        card.Name = "Logged item 2";
        card.Units.Single().Prices.Single().Value = 1_250;
        Assert.True((await products.Save(card)).IsOk);
        Assert.True((await products.Delete(item)).IsOk);

        var roles = Svc<EntityDB.ServicesFolder.UserFolder.RoleDataServices>();
        var role = (await roles.Save(0, "Auditors", [Permissions.ReportsView])).Value;
        Assert.True((await roles.Save(role, "Auditors", [Permissions.Print])).IsOk);

        var users = Svc<EntityDB.ServicesFolder.UserFolder.UserDataServices>();
        var userId = (await users.Save(new EntityDB.ServicesFolder.UserFolder.UserEdit(0, "Sara", "sara", role, true, "Passw0rd!"))).Value;
        Assert.True((await users.Save(new EntityDB.ServicesFolder.UserFolder.UserEdit(userId, "Sara", "sara", role, true, "N3wPass!"))).IsOk);

        var draft = (await Docs.SaveDraft(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 5_000 })).Value;
        Assert.True((await Docs.DeleteDraft(draft)).IsOk);

        var rows = await Reports.Audit(Today, Today);
        var created = Assert.Single(rows, r => r.Action == AuditAction.Create && r.Entity == AuditEntity.Product);
        Assert.Equal("Logged item", created.Record);
        var renamed = Assert.Single(rows, r => r.Action == AuditAction.Update && r.Entity == AuditEntity.Product);
        Assert.Equal(("Name=Logged item", "Name=Logged item 2"), (renamed.Before, renamed.After));
        var price = Assert.Single(rows, r => r.Action == AuditAction.Update && r.Entity == AuditEntity.ProductPrice);
        Assert.Equal(("Value=1000", "Value=1250"), (price.Before, price.After));
        Assert.Contains("Logged item", price.Record);
        var deleted = Assert.Single(rows, r => r.Action == AuditAction.Delete && r.Entity == AuditEntity.Product);
        Assert.Contains("Name=Logged item 2", deleted.Before);

        var perms = Assert.Single(rows, r => r.Entity == AuditEntity.Role && r.Action == AuditAction.Update && r.Before != null);
        Assert.Equal(("Auditors", $"Permissions={Permissions.ReportsView}", $"Permissions={Permissions.Print}"), (perms.Record, perms.Before, perms.After));
        var password = Assert.Single(rows, r => r.Entity == AuditEntity.User && r.Action == AuditAction.Update);
        Assert.Equal("Password=*", password.After);
        Assert.DoesNotContain(rows, r => (r.Before ?? "").Contains("Passw0rd") || (r.After ?? "").Contains("N3wPass"));

        var draftRow = Assert.Single(rows, r => r.Action == AuditAction.DeleteDraft);
        Assert.Equal(DocumentType.Receipt, draftRow.Type);
        Assert.Contains("Amount=5000", draftRow.Before);
        Assert.All(rows, r => Assert.Equal("admin", r.User, ignoreCase: true));
    }

    [Fact]
    public async Task Store_profile_saves_for_settings_managers_and_reads_for_everyone()
    {
        var store = Svc<StoreProfileDataServices>();
        Assert.Equal("", (await store.Get()).Name);

        var saved = await store.Save(new StoreProfile { Name = " Al Raed ", Phone = "0770", Address = "Baghdad", InvoiceFooter = "Thanks" });
        Assert.True(saved.IsOk, saved.ToString());
        Assert.True((await store.Save(new StoreProfile { Name = "Al Raed", Phone = "0771" })).IsOk);
        var read = await store.Get();
        Assert.Equal(("Al Raed", "0771"), (read.Name, read.Phone));
        await using (var db = Factory.Create()) Assert.Equal(1, await db.StoreProfiles.CountAsync());

        Assert.Equal("Err_FieldTooLong", (await store.Save(new StoreProfile { Name = new string('x', 201) })).Detail);

        await SignInAs(RoleCodes.Cashier);
        Assert.Equal("Al Raed", (await store.Get()).Name);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => store.Save(new StoreProfile { Name = "Other" }));
    }
}
