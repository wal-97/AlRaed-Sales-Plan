using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>Closing a shift with a cash count, and the shop's choice to refuse credit sales past a customer's limit.</summary>
public class ShiftAndCreditTests : BooksTest
{
    private CashCountService Counts => Svc<CashCountService>();

    private async Task<(int Item, int Unit)> Stocked(string name)
    {
        var (item, unit, _) = await Product(name);
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 100, 1_000)] });
        return (item, unit);
    }

    private Document CashSale(int item, int unit, decimal qty, decimal price) => new()
    {
        Type = DocumentType.Sale, AccountId = CashCustomer, WarehouseId = MainWh, PriceLevel = PriceLevel.Retail,
        CashBoxId = CashBox, Paid = qty * price, Lines = [Line(item, unit, qty, price)],
    };

    [Fact]
    public async Task A_shift_lists_the_box_moves_since_its_last_count_and_keeps_the_count_beside_the_books()
    {
        var (item, unit) = await Stocked("Shift item");
        var before = await Balance(CashBox);
        await Posted(CashSale(item, unit, 2, 1_500));
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 4_000 });

        var first = (await Counts.Summary(CashBox)).Value!;
        Assert.Null(first.ShiftStart);
        Assert.Equal(before + 7_000, first.ExpectedIqd);
        var sale = Assert.Single(first.Moves, m => m.Type == DocumentType.Sale);
        Assert.Equal((1, 3_000m, 0m), (sale.Count, sale.InIqd, sale.OutIqd));
        Assert.Equal(4_000m, Assert.Single(first.Moves, m => m.Type == DocumentType.Receipt).InIqd);

        // 500 short: kept as a record, the books do not change.
        var id = await Counts.Record(CashBox, before + 6_500, 0, "  short at close  ");
        Assert.True(id.IsOk, id.ToString());
        Assert.Equal(before + 7_000, await Balance(CashBox));
        await AssertBooks();
        var row = Assert.Single(await Counts.Counts(DateOnly.FromDateTime(DateTime.Today), DateOnly.FromDateTime(DateTime.Today)));
        Assert.Equal((-500m, "short at close", "Admin"), (row.DifferenceIqd, row.Notes, row.User));

        // The next shift starts at that count: only what is posted after it shows.
        var next = (await Counts.Summary(CashBox)).Value!;
        Assert.NotNull(next.ShiftStart);
        Assert.Empty(next.Moves);
        await Posted(CashSale(item, unit, 1, 1_500));
        Assert.Equal(1_500m, Assert.Single((await Counts.Summary(CashBox)).Value!.Moves).InIqd);

        Assert.Equal("Err_NegativeAmount", (await Counts.Record(CashBox, -1, 0, null)).Detail);
        Assert.Equal(ResultCode.NotFound, (await Counts.Record(Customer, 0, 0, null)).Code);
    }

    [Fact]
    public async Task A_cashier_bound_to_a_box_counts_only_that_box()
    {
        var other = (await Svc<AccountDataServices>().Save(new Account { Name = "Second box", Kind = AccountKind.CashBox })).Value;
        await using (var db = Factory.Create())
        {
            var role = await db.Roles.Where(r => r.SystemCode == RoleCodes.Cashier).Select(r => r.Id).SingleAsync();
            Assert.True((await Svc<UserDataServices>().Save(new UserEdit(0, "Ali", "ali", role, true, "Passw0rd!", CashBox))).IsOk);
        }
        Assert.True((await Svc<UserDataServices>().SignIn("ali", "Passw0rd!")).IsOk);

        Assert.Equal([CashBox], (await Counts.Boxes()).Select(b => b.Id));
        Assert.True((await Counts.Summary(CashBox)).IsOk);
        Assert.Equal("Err_OwnCashBoxOnly", (await Counts.Summary(other)).Detail);
        Assert.Equal("Err_OwnCashBoxOnly", (await Counts.Record(other, 0, 0, null)).Detail);
        Assert.True((await Counts.Record(CashBox, 0, 0, null)).IsOk);
        // The report of counts is for those who see reports.
        await Assert.ThrowsAsync<PermissionDeniedException>(() => Counts.Counts(DateOnly.MinValue, DateOnly.MaxValue));
    }

    [Fact]
    public async Task A_shop_that_refuses_credit_past_the_limit_refuses_the_posting_but_not_a_paid_sale()
    {
        var store = Svc<StoreProfileDataServices>();
        var profile = await store.Get();
        profile.Name = "Shop";
        profile.RefuseOverCreditLimit = true;
        Assert.True((await store.Save(profile)).IsOk);
        Assert.True((await store.Get()).RefuseOverCreditLimit);

        var limited = (await Svc<AccountDataServices>().Save(new Account { Name = "Limited", Kind = AccountKind.Customer, CreditLimit = 10_000 })).Value;
        var (item, unit) = await Stocked("Limited item");
        Document Sale(decimal qty, decimal paid) => new()
        {
            Type = DocumentType.Sale, AccountId = limited, WarehouseId = MainWh, PriceLevel = PriceLevel.Retail,
            CashBoxId = paid > 0 ? CashBox : null, Paid = paid, Lines = [Line(item, unit, qty, 1_500)],
        };

        var over = (await Docs.SaveDraft(Sale(10, 0))).Value;    // 15,000 on credit past 10,000
        Assert.Equal(new CreditWarning(10_000, 0, 15_000, Refuses: true), await Docs.CreditCheck(over));
        var refused = await Docs.Post(over);
        Assert.Equal(("Err_OverCreditLimit", ResultCode.Rejected), (refused.Detail, refused.Code));
        Assert.Equal(0m, await Balance(limited));
        await AssertBooks();

        // Within the limit, or paid in full, it posts.
        Assert.True((await Docs.Post((await Docs.SaveDraft(Sale(6, 0))).Value)).IsOk);
        Assert.True((await Docs.Post((await Docs.SaveDraft(Sale(10, 15_000))).Value)).IsOk);
        Assert.Equal(9_000m, await Balance(limited));
        await AssertBooks();

        // Back to warning only: the same kind of sale posts again.
        profile.RefuseOverCreditLimit = false;
        Assert.True((await store.Save(profile)).IsOk);
        Assert.True((await Docs.Post((await Docs.SaveDraft(Sale(2, 0))).Value)).IsOk);
        Assert.Equal(12_000m, await Balance(limited));
    }
}
