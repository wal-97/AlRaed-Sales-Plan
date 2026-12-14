using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>Account transfer vouchers: dinars and dollars moved between two accounts in one voucher.</summary>
public class AccountTransferTests : BooksTest
{
    private int _otherBox;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _otherBox = (await Svc<AccountDataServices>().Save(new Account { Name = "Hanan box", Kind = AccountKind.CashBox })).Value;
        var today = DateOnly.FromDateTime(DateTime.Today);
        Assert.True((await Svc<ExchangeRateDataServices>().Save(new ExchangeRate { Date = today, UsdToIqd = 1_300 })).IsOk);
        // Ali's box (CashBox) opens with 100,000 IQD and 500 USD.
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Amount = 100_000 });
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = CashBox, Currency = Currency.USD, Amount = 500 });
    }

    private static Document Transfer(int from, int to, decimal iqd, decimal usd = 0) =>
        new() { Type = DocumentType.AccountTransfer, AccountId = from, TargetAccountId = to, Amount = iqd, UsdAmount = usd };

    [Fact]
    public async Task Transfer_moves_dinars_and_dollars_between_cash_boxes_and_reverses()
    {
        var id = await Posted(Transfer(CashBox, _otherBox, 40_000, 200));

        Assert.Equal(60_000m, await Balance(CashBox));
        Assert.Equal(300m, await Balance(CashBox, Currency.USD));
        Assert.Equal(40_000m, await Balance(_otherBox));
        Assert.Equal(200m, await Balance(_otherBox, Currency.USD));

        var saved = (await Docs.Get(id))!;
        Assert.Equal(_otherBox, saved.TargetAccountId);
        Assert.Equal(200m, saved.UsdAmount);
        Assert.Equal(Currency.IQD, saved.Currency);
        Assert.NotNull(saved.Number);

        // Balances of the voucher's own moment, even after a later transfer.
        await Posted(Transfer(CashBox, _otherBox, 10_000));
        var around = await Docs.BalancesAround(CashBox, id);
        Assert.Equal((100_000m, 60_000m), around[Currency.IQD]);
        Assert.Equal((500m, 300m), around[Currency.USD]);

        var reversed = await Docs.Reverse(id, "wrong box", Guid.NewGuid().ToString("N"));
        Assert.True(reversed.IsOk, reversed.ToString());
        await AssertBooks();
        Assert.Equal(90_000m, await Balance(CashBox));
        Assert.Equal(500m, await Balance(CashBox, Currency.USD));
        Assert.Equal(10_000m, await Balance(_otherBox));
        Assert.Equal(0m, await Balance(_otherBox, Currency.USD));
    }

    [Fact]
    public async Task Transfer_between_any_accounts_in_one_currency_only()
    {
        await Posted(Transfer(Customer, Supplier, 0, 25));
        Assert.Equal(-25m, await Balance(Customer, Currency.USD));
        Assert.Equal(25m, await Balance(Supplier, Currency.USD));
        Assert.Equal(0m, await Balance(Customer));
    }

    [Fact]
    public async Task Transfer_rejects_same_account_missing_target_no_amount_negative_and_system_accounts()
    {
        Assert.Equal("Err_TransferSameAccount", (await Docs.SaveDraft(Transfer(CashBox, CashBox, 1_000))).Detail);
        Assert.Equal("Err_TargetAccountRequired",
            (await Docs.SaveDraft(new Document { Type = DocumentType.AccountTransfer, AccountId = CashBox, Amount = 1_000 })).Detail);
        Assert.Equal("Err_AmountRequired", (await Docs.SaveDraft(Transfer(CashBox, _otherBox, 0, 0))).Detail);
        Assert.Equal("Err_NegativeAmount", (await Docs.SaveDraft(Transfer(CashBox, _otherBox, 1_000, -5))).Detail);
        Assert.Equal("Err_AccountRequired", (await Docs.SaveDraft(Transfer(CashCustomer, _otherBox, 1_000))).Detail);
        Assert.Equal("Err_TargetAccountRequired", (await Docs.SaveDraft(Transfer(CashBox, CashCustomer, 1_000))).Detail);
    }

    [Fact]
    public async Task A_bound_cashier_transfers_only_out_of_their_own_box()
    {
        await using (var db = Factory.Create())
        {
            var role = await db.Roles.Where(r => r.SystemCode == RoleCodes.Cashier).Select(r => r.Id).SingleAsync();
            Assert.True((await Svc<UserDataServices>().Save(new UserEdit(0, "Ali", "ali", role, true, "Passw0rd!", CashBox))).IsOk);
        }
        Assert.True((await Svc<UserDataServices>().SignIn("ali", "Passw0rd!")).IsOk);
        Assert.True(Ctx.Has(Permissions.AccountTransferPost));

        // Out of their own box into a colleague's box: allowed (docs/01 §7).
        await Posted(Transfer(CashBox, _otherBox, 5_000));
        Assert.Equal(5_000m, await Balance(_otherBox));
        // Out of the colleague's box, or between two other accounts: refused.
        Assert.Equal("Err_OwnCashBoxOnly", (await Docs.SaveDraft(Transfer(_otherBox, CashBox, 1_000))).Detail);
        Assert.Equal("Err_OwnCashBoxOnly", (await Docs.SaveDraft(Transfer(Customer, Supplier, 1_000))).Detail);
    }

    [Fact]
    public async Task Statement_names_the_other_side_of_each_movement()
    {
        await Posted(Transfer(CashBox, _otherBox, 40_000));
        await Posted(new Document { Type = DocumentType.Receipt, AccountId = Customer, CashBoxId = CashBox, Amount = 5_000 });

        var box = await Svc<EntityDB.ServicesFolder.Posting.ReportService>().StatementBothCurrencies(CashBox, null, null);
        Assert.Null(box[0].Counterparty); // the opening line
        Assert.Contains(box, r => r.Type == DocumentType.AccountOpening && r.Counterparty != null);
        Assert.Contains(box, r => r.Type == DocumentType.AccountTransfer && r.Counterparty == "Hanan box" && r.CreditIqd == 40_000);
        Assert.Contains(box, r => r.Type == DocumentType.Receipt && r.Counterparty == "Customer A" && r.DebitIqd == 5_000);

        var hanan = await Svc<EntityDB.ServicesFolder.Posting.ReportService>().StatementBothCurrencies(_otherBox, null, null);
        Assert.Contains(hanan, r => r.Type == DocumentType.AccountTransfer && r.Counterparty == "Main cash" && r.DebitIqd == 40_000);
    }

    [Fact]
    public async Task Main_cash_box_is_seeded_as_an_ordinary_box_that_cannot_be_deleted_or_rekinded()
    {
        var accounts = Svc<AccountDataServices>();
        var main = await accounts.GetBySystemCode(SystemAccounts.MainCashBox);
        Assert.NotNull(main);
        Assert.Equal(AccountKind.CashBox, main.Kind);
        Assert.False(main.IsSystem);
        Assert.True(main.IsActive);
        Assert.Equal("الصندوق الرئيسي", main.Name);

        // It works like any box: funded by an opening balance, then transfers out of it.
        await Posted(new Document { Type = DocumentType.AccountOpening, AccountId = main.Id, Amount = 70_000 });
        await Posted(Transfer(main.Id, CashBox, 20_000));
        Assert.Equal(50_000m, await Balance(main.Id));

        Assert.Equal("Err_SystemRecord", (await accounts.Delete(main.Id)).Detail);
        main.Kind = AccountKind.Customer;
        Assert.Equal("Err_SystemRecord", (await accounts.Save(main)).Detail);
        main.Kind = AccountKind.CashBox;
        main.Name = "Main box";
        Assert.True((await accounts.Save(main)).IsOk);
    }
}
