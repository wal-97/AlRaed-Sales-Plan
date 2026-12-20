using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>The income voucher with revenue accounts, the customer credit limit, and the shop logo.</summary>
public class AdditionsTests : BooksTest
{
    private AccountDataServices Accounts => Svc<AccountDataServices>();

    [Fact]
    public async Task An_income_voucher_takes_money_from_a_revenue_account_into_the_cash_box()
    {
        var revenue = (await Accounts.Save(new Account { Name = "Rent received", Kind = AccountKind.Revenue })).Value;
        var income = await Posted(new Document { Type = DocumentType.Income, AccountId = revenue, CashBoxId = CashBox, Amount = 50_000 });
        Assert.Equal(50_000m, await Balance(CashBox));
        Assert.Equal(-50_000m, await Balance(revenue));

        // Only a revenue account, and a cash box, are accepted.
        var wrong = await Docs.SaveDraft(new Document { Type = DocumentType.Income, AccountId = ExpenseAcc, CashBoxId = CashBox, Amount = 1_000 });
        Assert.Equal(ResultCode.Invalid, wrong.Code);
        var noBox = await Docs.SaveDraft(new Document { Type = DocumentType.Income, AccountId = revenue, Amount = 1_000 });
        Assert.Equal(ResultCode.Invalid, noBox.Code);

        var row = Assert.Single(await Svc<ReportService>().Documents(DocumentType.Income, DateOnly.MinValue, DateOnly.MaxValue));
        Assert.Equal(50_000m, row.Net);

        Assert.True((await Docs.Reverse(income, "entered twice", Guid.NewGuid().ToString("N"))).IsOk);
        await AssertBooks();
        Assert.Equal((0m, 0m), (await Balance(CashBox), await Balance(revenue)));
    }

    [Fact]
    public async Task The_last_price_is_the_newest_posted_invoice_of_that_account_and_packaging()
    {
        var (item, unit, carton) = await Product("Priced item", cartonFactor: 10);
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 50, 1_000)] });
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 50, 1_100)] });
        Assert.Equal(1_100m, (await Docs.LastPrice(Supplier, item, unit, DocumentType.Purchase))!.Price);
        // Another packaging, and a customer the supplier's invoices say nothing about.
        Assert.Null(await Docs.LastPrice(Supplier, item, carton, DocumentType.Purchase));
        Assert.Null(await Docs.LastPrice(Customer, item, unit, DocumentType.Sale));

        Document Sale(int account, decimal price, decimal discount, decimal paid = 0) => new()
        {
            Type = DocumentType.Sale, AccountId = account, WarehouseId = MainWh, PriceLevel = PriceLevel.Retail,
            CashBoxId = paid > 0 ? CashBox : null, Paid = paid, Lines = [Line(item, unit, 1, price, discount)],
        };
        var first = await Posted(Sale(Customer, 1_500, 100));
        var last = Assert.IsType<LastPrice>(await Docs.LastPrice(Customer, item, unit, DocumentType.Sale));
        Assert.Equal((1_500m, 100m), (last.Price, last.UnitDiscount));
        // A draft is not a price given; a reversed invoice no longer counts.
        Assert.True((await Docs.SaveDraft(Sale(Customer, 9_999, 0))).IsOk);
        Assert.Equal(1_500m, (await Docs.LastPrice(Customer, item, unit, DocumentType.Sale))!.Price);
        Assert.True((await Docs.Reverse(first, "wrong price", Guid.NewGuid().ToString("N"))).IsOk);
        await AssertBooks();
        Assert.Null(await Docs.LastPrice(Customer, item, unit, DocumentType.Sale));
        // The cash customer's invoices are many people's: no last price.
        await Posted(Sale(CashCustomer, 1_600, 0, paid: 1_600));
        Assert.Null(await Docs.LastPrice(CashCustomer, item, unit, DocumentType.Sale));
    }

    [Fact]
    public async Task The_credit_limit_warns_on_a_credit_sale_past_it_and_not_on_a_paid_one()
    {
        var limited = (await Accounts.Save(new Account { Name = "Limited", Kind = AccountKind.Customer, CreditLimit = 20_000 })).Value;
        Assert.Equal(20_000m, (await Accounts.List()).Single(a => a.Id == limited).CreditLimit);
        // Only customers keep a limit; a negative one is refused.
        var supplier = (await Accounts.Save(new Account { Name = "No limit", Kind = AccountKind.Supplier, CreditLimit = 5_000 })).Value;
        Assert.Null((await Accounts.List()).Single(a => a.Id == supplier).CreditLimit);
        Assert.Equal(ResultCode.Invalid, (await Accounts.Save(new Account { Name = "Negative", Kind = AccountKind.Customer, CreditLimit = -1 })).Code);

        var (item, unit, _) = await Product("Limited item");
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = Supplier, WarehouseId = MainWh, Lines = [Line(item, unit, 100, 1_000)] });
        Document Sale(decimal qty, decimal paid = 0) => new()
        {
            Type = DocumentType.Sale, AccountId = limited, WarehouseId = MainWh, PriceLevel = PriceLevel.Retail,
            CashBoxId = paid > 0 ? CashBox : null, Paid = paid, Lines = [Line(item, unit, qty, 1_500)],
        };

        var first = (await Docs.SaveDraft(Sale(10))).Value;        // 15,000 on credit: within 20,000
        Assert.Null(await Docs.CreditCheck(first));
        Assert.True((await Docs.Post(first)).IsOk);
        await AssertBooks();

        var second = (await Docs.SaveDraft(Sale(5))).Value;        // 7,500 more would make 22,500
        Assert.Equal(new CreditWarning(20_000, 15_000, 22_500), await Docs.CreditCheck(second));
        var paid = (await Docs.SaveDraft(Sale(5, paid: 7_500))).Value; // paid in full: owes nothing more
        Assert.Null(await Docs.CreditCheck(paid));
        // The limit warns only: the sale still posts.
        Assert.True((await Docs.Post(second)).IsOk);
        await AssertBooks();
        Assert.Equal(22_500m, await Balance(limited));
    }

    [Fact]
    public async Task The_shop_logo_is_a_small_png_or_jpeg_and_can_be_cleared()
    {
        var store = Svc<StoreProfileDataServices>();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        Assert.True((await store.Save(new StoreProfile { Name = "Shop", Logo = png })).IsOk);
        Assert.Equal(png, (await store.Get()).Logo);

        Assert.Equal(ResultCode.Invalid, (await store.Save(new StoreProfile { Name = "Shop", Logo = [1, 2, 3, 4] })).Code);
        var tooBig = new byte[StoreProfileDataServices.MaxLogoBytes + 1];
        tooBig[0] = 0xFF; tooBig[1] = 0xD8; tooBig[2] = 0xFF;
        Assert.Equal(ResultCode.Invalid, (await store.Save(new StoreProfile { Name = "Shop", Logo = tooBig })).Code);
        Assert.Equal(png, (await store.Get()).Logo);

        Assert.True((await store.Save(new StoreProfile { Name = "Shop", Logo = null })).IsOk);
        Assert.Null((await store.Get()).Logo);
    }
}
