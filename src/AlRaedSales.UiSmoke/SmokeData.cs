using AlRaedSales.Utils;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.UiSmoke;

/// <summary>Sample data through the real services (signed in as the administrator), so every screen has rows to show.</summary>
internal sealed class SmokeData
{
    public const string CashierLogName = "cashier";
    public const string CashierPassword = "1";

    public int PostedSale { get; private set; }
    public int PostedReceipt { get; private set; }
    public int TeaProduct { get; private set; }
    public int TeaUnit { get; private set; }
    public int CustomerAccount { get; private set; }
    public int SupplierAccount { get; private set; }
    public int MainWarehouse { get; private set; }

    public async Task Seed()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        Ok(await SD.Get<ExchangeRateDataServices>().Save(new ExchangeRate { Date = today, UsdToIqd = 1_310 }), "rate");
        var group = Ok(await SD.Get<GroupDataServices>().Save(new ProductGroup { Name = "مواد غذائية" }), "group");
        var company = Ok(await SD.Get<CompanyDataServices>().Save(new Company { Name = "شركة الرافدين" }), "company");

        var acc = SD.Get<AccountDataServices>();
        var cashBox = (await acc.GetBySystemCode(SystemAccounts.MainCashBox))?.Id
            ?? throw new InvalidOperationException("main cash box was not seeded");
        var customer = Ok(await acc.Save(new Account { Name = "أحمد علي", Kind = AccountKind.Customer, Phone = "07701234567" }), "customer");
        CustomerAccount = customer;
        var supplier = Ok(await acc.Save(new Account { Name = "مورد البصرة", Kind = AccountKind.Supplier }), "supplier");
        SupplierAccount = supplier;
        Ok(await acc.Save(new Account { Name = "إيجار المحل", Kind = AccountKind.Expense }), "expense");

        var products = SD.Get<ProductDataServices>();
        var tea = Ok(await products.Save(new Product
        {
            Name = "شاي أحمد 500 غم", GroupId = group, CompanyId = company,
            Units =
            [
                new ProductUnit { Name = "قطعة", Factor = 1, IsBase = true, Barcode = "6281000000011",
                    Prices = [new ProductPrice { PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = 4_000 }] },
                new ProductUnit { Name = "كارتون", Factor = 12, Barcode = "6281000000028" },
            ],
        }), "product");
        TeaProduct = tea;
        TeaUnit = (await products.Get(tea))!.Units.Single(u => u.IsBase).Id;
        var milk = Ok(await products.Save(new Product
        {
            Name = "حليب طويل الأجل", GroupId = group, TrackBatches = true,
            MinimumQuantityAlertEnabled = true, MinimumQuantityAlertValue = 1_000,
            Units = [new ProductUnit { Name = "علبة", Factor = 1, IsBase = true,
                Prices = [new ProductPrice { PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = 1_500 }] }],
        }), "batch product");
        var milkUnit = (await products.Get(milk))!.Units.Single(u => u.IsBase).Id;

        int mainWh, saleId;
        await using (var db = SD.Get<AppDbContextFactory>().Create())
            mainWh = await db.Warehouses.Where(w => w.SystemCode == SystemWarehouses.Main).Select(w => w.Id).SingleAsync();
        MainWarehouse = mainWh;

        var docs = SD.Get<DocumentService>();
        async Task<int> Posted(Document d)
        {
            var saved = Ok(await docs.SaveDraft(d), $"save {d.Type}");
            var posted = await docs.Post(saved);
            if (!posted.IsOk) throw new InvalidOperationException($"post {d.Type}: {posted}");
            return saved;
        }

        await Posted(new Document { Type = DocumentType.OpeningStock, WarehouseId = mainWh,
            Lines = [new DocumentLine { ProductId = tea, UnitId = TeaUnit, Quantity = 100, Price = 3_000 }] });
        await Posted(new Document { Type = DocumentType.Purchase, AccountId = supplier, WarehouseId = mainWh, Lines =
        [
            new DocumentLine { ProductId = milk, UnitId = milkUnit, Quantity = 24, Price = 1_000, BatchNo = "B-01", ExpiryDate = today.AddMonths(3) },
            new DocumentLine { ProductId = tea, UnitId = TeaUnit, Quantity = 20, Price = 3_000 },
        ] });
        PostedSale = await Posted(new Document { Type = DocumentType.Sale, AccountId = customer, WarehouseId = mainWh, Lines =
        [
            new DocumentLine { ProductId = tea, UnitId = TeaUnit, Quantity = 10, Price = 4_000 },
            new DocumentLine { ProductId = milk, UnitId = milkUnit, Quantity = 4, Price = 1_500 },
        ] });
        saleId = await Posted(new Document { Type = DocumentType.Sale, AccountId = customer, WarehouseId = mainWh,
            Lines = [new DocumentLine { ProductId = tea, UnitId = TeaUnit, Quantity = 30, Price = 4_000 }] });
        Ok(await SD.Get<InstallmentService>().CreatePlan(saleId, 4, today.AddMonths(1), null), "plan");
        PostedReceipt = await Posted(new Document { Type = DocumentType.Receipt, AccountId = customer, CashBoxId = cashBox, Amount = 30_000,
            Applications = [new PaymentApplication { DocumentId = saleId, Amount = 30_000 }] });
        Ok(await docs.SaveDraft(new Document { Type = DocumentType.Sale, AccountId = customer, WarehouseId = mainWh,
            Lines = [new DocumentLine { ProductId = tea, UnitId = TeaUnit, Quantity = 1, Price = 4_000 }] }), "draft");

        int cashierRole;
        await using (var db = SD.Get<AppDbContextFactory>().Create())
            cashierRole = await db.Roles.Where(r => r.SystemCode == RoleCodes.Cashier).Select(r => r.Id).SingleAsync();
        Ok(await SD.Get<UserDataServices>().Save(new UserEdit(0, "كاشير 1", CashierLogName, cashierRole, true, CashierPassword, cashBox)), "cashier");
    }

    private static int Ok(Domain.Result<int> r, string what) =>
        r.IsOk ? r.Value : throw new InvalidOperationException($"seed {what}: {r}");
}
