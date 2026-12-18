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
