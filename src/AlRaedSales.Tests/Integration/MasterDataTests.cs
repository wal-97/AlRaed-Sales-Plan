using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

public class ProductTests : DbTest
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SignInAsAdmin();
    }

    private static Product Carton(string name, string pieceCode, string cartonCode) => new()
    {
        Name = name,
        Units =
        [
            new ProductUnit { Name = "piece", Factor = 1, IsBase = true, Barcode = pieceCode,
                Prices = [new ProductPrice { PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = 1250.5m }] },
            new ProductUnit { Name = "carton", Factor = 12, Barcode = cartonCode,
                Prices = [new ProductPrice { PriceLevel = PriceLevel.Wholesale, Currency = Currency.USD, Value = 9.1234m }] },
        ],
    };

    [Fact]
    public async Task Barcode_of_another_products_active_unit_is_rejected_with_the_owner_name()
    {
        var svc = Svc<ProductDataServices>();
        Assert.True((await svc.Save(Carton("Tea", "111", "112"))).IsOk);
        var r = await svc.Save(Carton("Sugar", "211", "112"));
        Assert.Equal(ResultCode.Duplicate, r.Code);
        Assert.Equal("Err_BarcodeOwned", r.Detail);
        Assert.Equal("112|Tea", r.Arg);
    }

    [Fact]
    public async Task Same_barcode_twice_in_one_card_is_rejected()
    {
        var r = await Svc<ProductDataServices>().Save(Carton("Tea", "111", "111"));
        Assert.Equal(ResultCode.Duplicate, r.Code);
    }

    [Fact]
    public async Task Deactivating_a_product_does_not_free_its_barcodes()
    {
        var svc = Svc<ProductDataServices>();
        var tea = Carton("Tea", "111", "112");
        var id = (await svc.Save(tea)).Value;
        var stored = (await svc.Get(id))!;
        stored.IsActive = false;
        Assert.True((await svc.Save(stored)).IsOk);
        Assert.Equal(ResultCode.Duplicate, (await svc.Save(Carton("Sugar", "211", "112"))).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Factor_must_be_positive(int factor)
    {
        var p = Carton("Tea", "111", "112");
        p.Units[1].Factor = factor;
        var r = await Svc<ProductDataServices>().Save(p);
        Assert.Equal("Err_FactorPositive", r.Detail);
    }

    [Fact]
    public async Task Exactly_one_base_unit_with_factor_one()
    {
        var svc = Svc<ProductDataServices>();
        var two = Carton("Tea", "111", "112");
        two.Units[1].IsBase = true;
        Assert.Equal("Err_OneBaseUnit", (await svc.Save(two)).Detail);

        var none = Carton("Tea", "111", "112");
        none.Units[0].IsBase = false;
        Assert.Equal("Err_OneBaseUnit", (await svc.Save(none)).Detail);

        var badFactor = Carton("Tea", "111", "112");
        badFactor.Units[0].Factor = 2;
        Assert.Equal("Err_BaseFactorOne", (await svc.Save(badFactor)).Detail);
    }

    [Fact]
    public async Task Opening_and_saving_a_card_without_edits_changes_no_stored_value()
    {
        var svc = Svc<ProductDataServices>();
        var id = (await svc.Save(Carton("Tea", "111", "112"))).Value;

        async Task<string> Snapshot()
        {
            await using var db = Factory.Create();
            var units = await db.ProductUnits.Where(u => u.ProductId == id).OrderBy(u => u.Id)
                .Select(u => new { u.Id, u.Name, u.Factor, u.Barcode, u.IsBase, u.IsActive }).ToListAsync();
            var prices = await db.ProductPrices.Where(x => units.Select(u => u.Id).Contains(x.ProductUnitId)).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.ProductUnitId, x.PriceLevel, x.Currency, x.Value }).ToListAsync();
            var p = await db.Products.Where(x => x.Id == id)
                .Select(x => new { x.Name, x.Kind, x.CostCurrency, x.SaleCurrency, x.CostMethod, x.IsActive }).SingleAsync();
            return System.Text.Json.JsonSerializer.Serialize(new { p, units, prices });
        }

        var before = await Snapshot();
        Assert.True((await svc.Save((await svc.Get(id))!)).IsOk);
        Assert.Equal(before, await Snapshot());
        Assert.Contains("1250.5", before); // fractional IQD stored in full, not rounded for display
    }

    [Fact]
    public async Task Purchase_and_sale_prices_coexist_and_keep_manual_status()
    {
        var product = new Product
        {
            Name = "Oil",
            Units =
            [
                new ProductUnit
                {
                    Name = "piece", Factor = 1, IsBase = true,
                    Prices =
                    [
                        new ProductPrice
                        {
                            PriceKind = ProductPriceKind.Purchase, PriceLevel = PriceLevel.Retail,
                            Currency = Currency.IQD, Value = 1250.1234m, IsManual = true,
                        },
                        new ProductPrice
                        {
                            PriceKind = ProductPriceKind.Sale, PriceLevel = PriceLevel.Retail,
                            Currency = Currency.IQD, Value = 1500.5678m,
                        },
                    ],
                },
            ],
        };
        var svc = Svc<ProductDataServices>();
        var saved = await svc.Save(product);
        Assert.True(saved.IsOk, saved.ToString());

        var prices = (await svc.Get(saved.Value))!.Units.Single().Prices;
        Assert.Equal(1250.1234m, prices.Single(p => p.PriceKind == ProductPriceKind.Purchase).Value);
        Assert.True(prices.Single(p => p.PriceKind == ProductPriceKind.Purchase).IsManual);
        Assert.Equal(1500.5678m, prices.Single(p => p.PriceKind == ProductPriceKind.Sale).Value);
    }

    [Fact]
    public async Task Separate_currencies_and_cost_method_are_saved_on_the_product()
    {
        var product = Carton("Flour", "311", "312");
        product.CostCurrency = Currency.USD;
        product.SaleCurrency = Currency.IQD;
        product.CostMethod = ProductCostMethod.LastPurchase;

        var svc = Svc<ProductDataServices>();
        var saved = await svc.Save(product);
        Assert.True(saved.IsOk, saved.ToString());
        var loaded = (await svc.Get(saved.Value))!;
        Assert.Equal(Currency.USD, loaded.CostCurrency);
        Assert.Equal(Currency.IQD, loaded.SaleCurrency);
        Assert.Equal(ProductCostMethod.LastPurchase, loaded.CostMethod);
    }

    [Fact]
    public async Task Expiry_settings_and_allocated_batches_round_trip_with_product()
    {
        var product = Carton("Expiry tea", "411", "412");
        product.ExpiryEnabled = true;
        product.ExpiryAlertDays = 10;
        product.ExpiryMode = ExpiryMode.Multiple;
        product.ExpiryBatchType = ExpiryBatchType.ExpiryAndBatchNumber;
        product.ExpiryDateFormat = ExpiryDateFormat.YearMonth;
        product.ExpiryWithdrawalMethod = ExpiryWithdrawalMethod.OldestAdded;
        product.ExpiryBatches =
        [
            new ProductExpiryBatch { BatchNo = "White", ExpiryDate = new DateOnly(2028, 4, 1), AllocatedQuantity = 25 },
            new ProductExpiryBatch { BatchNo = "Black", ExpiryDate = new DateOnly(2028, 7, 1), AllocatedQuantity = 25 },
        ];

        var svc = Svc<ProductDataServices>();
        var saved = await svc.Save(product);
        Assert.True(saved.IsOk, saved.ToString());
        var loaded = (await svc.Get(saved.Value))!;

        Assert.True(loaded.ExpiryEnabled);
        Assert.Equal(10, loaded.ExpiryAlertDays);
        Assert.Equal(ExpiryMode.Multiple, loaded.ExpiryMode);
        Assert.Equal(ExpiryBatchType.ExpiryAndBatchNumber, loaded.ExpiryBatchType);
        Assert.Equal(ExpiryDateFormat.YearMonth, loaded.ExpiryDateFormat);
        Assert.Equal(ExpiryWithdrawalMethod.OldestAdded, loaded.ExpiryWithdrawalMethod);
        Assert.Equal(50m, loaded.ExpiryBatches.Sum(b => b.AllocatedQuantity));
        Assert.Equal(new DateOnly(2028, 4, 1), loaded.ExpiryBatches[0].ExpiryDate);

        loaded.ExpiryBatches.RemoveAt(0);
        loaded.ExpiryBatches.Add(new ProductExpiryBatch
        {
            BatchNo = "White",
            ExpiryDate = new DateOnly(2029, 4, 1),
            AllocatedQuantity = 20,
        });
        var replaced = await svc.Save(loaded);
        Assert.True(replaced.IsOk, replaced.ToString());
        Assert.Contains((await svc.Get(saved.Value))!.ExpiryBatches,
            batch => batch.BatchNo == "White" && batch.ExpiryDate == new DateOnly(2029, 4, 1));
        Assert.True((await svc.Delete(saved.Value)).IsOk);
    }

    [Fact]
    public async Task Alert_settings_round_trip_with_product()
    {
        var product = Carton("Alert tea", "431", "432");
        product.MinimumQuantityAlertEnabled = true;
        product.MinimumQuantityAlertValue = 10.5m;
        product.MaximumQuantityAlertEnabled = true;
        product.MaximumQuantityAlertValue = 200;
        product.SafetyStockAlertEnabled = true;
        product.SafetyStockAlertValue = 10.5m;
        product.StagnationAlertEnabled = true;
        product.StagnationAlertDays = 45;
        product.MonthlySalesTargetEnabled = false;
        product.MonthlySalesTargetValue = 300;

        var svc = Svc<ProductDataServices>();
        var saved = await svc.Save(product);
        Assert.True(saved.IsOk, saved.ToString());
        var loaded = (await svc.Get(saved.Value))!;

        Assert.True(loaded.MinimumQuantityAlertEnabled);
        Assert.Equal(10.5m, loaded.MinimumQuantityAlertValue);
        Assert.True(loaded.MaximumQuantityAlertEnabled);
        Assert.Equal(200m, loaded.MaximumQuantityAlertValue);
        Assert.True(loaded.SafetyStockAlertEnabled);
        Assert.Equal(10.5m, loaded.SafetyStockAlertValue);
        Assert.True(loaded.StagnationAlertEnabled);
        Assert.Equal(45, loaded.StagnationAlertDays);
        Assert.False(loaded.MonthlySalesTargetEnabled);
        Assert.Equal(300m, loaded.MonthlySalesTargetValue);

        loaded.MaximumQuantityAlertEnabled = false;
        loaded.StagnationAlertDays = 60;
        Assert.True((await svc.Save(loaded)).IsOk);
        var edited = (await svc.Get(saved.Value))!;
        Assert.False(edited.MaximumQuantityAlertEnabled);
        Assert.Equal(60, edited.StagnationAlertDays);
    }

    [Fact]
    public async Task Product_image_is_saved_replaced_removed_and_deleted_with_product()
    {
        var svc = Svc<ProductDataServices>();
        var product = Carton("Image tea", "441", "442");
        product.Image = new ProductImage { Data = [1, 2, 3] };
        var saved = await svc.Save(product);
        Assert.True(saved.IsOk, saved.ToString());
        var loaded = (await svc.Get(saved.Value))!;
        Assert.Equal(new byte[] { 1, 2, 3 }, loaded.Image!.Data);

        loaded.Image = new ProductImage { Data = [9, 8] };
        Assert.True((await svc.Save(loaded)).IsOk);
        loaded = (await svc.Get(saved.Value))!;
        Assert.Equal(new byte[] { 9, 8 }, loaded.Image!.Data);

        loaded.Image = null;
        Assert.True((await svc.Save(loaded)).IsOk);
        Assert.Null((await svc.Get(saved.Value))!.Image);

        var tooLarge = Carton("Huge image", "443", "444");
        tooLarge.Image = new ProductImage { Data = new byte[ProductDataServices.MaxImageBytes + 1] };
        Assert.Equal("Err_ProductImageInvalid", (await svc.Save(tooLarge)).Detail);

        loaded.Image = new ProductImage { Data = [7] };
        Assert.True((await svc.Save(loaded)).IsOk);
        Assert.True((await svc.Delete(saved.Value)).IsOk);
        await using var db = Factory.Create();
        Assert.False(await db.ProductImages.AnyAsync(i => i.ProductId == saved.Value));
    }

    [Fact]
    public async Task Alert_settings_reject_negative_and_inconsistent_limits()
    {
        var svc = Svc<ProductDataServices>();

        var negative = Carton("Negative alert", "433", "434");
        negative.StagnationAlertDays = -1;
        Assert.Equal("Err_AlertValueInvalid", (await svc.Save(negative)).Detail);

        var maxNotAboveMin = Carton("Max equals min", "435", "436");
        maxNotAboveMin.MinimumQuantityAlertEnabled = maxNotAboveMin.MaximumQuantityAlertEnabled = true;
        maxNotAboveMin.MinimumQuantityAlertValue = maxNotAboveMin.MaximumQuantityAlertValue = 20;
        Assert.Equal("Err_AlertMaximumGreaterThanMinimum", (await svc.Save(maxNotAboveMin)).Detail);

        var safetyAboveMin = Carton("Safety above min", "437", "438");
        safetyAboveMin.MinimumQuantityAlertEnabled = safetyAboveMin.SafetyStockAlertEnabled = true;
        safetyAboveMin.MinimumQuantityAlertValue = 5;
        safetyAboveMin.SafetyStockAlertValue = 6;
        Assert.Equal("Err_AlertSafetyAtMostMinimum", (await svc.Save(safetyAboveMin)).Detail);

        // The limits are compared only when both alerts are enabled.
        var disabledPair = Carton("Disabled pair", "439", "440");
        disabledPair.MinimumQuantityAlertValue = 50;
        disabledPair.MaximumQuantityAlertEnabled = true;
        disabledPair.MaximumQuantityAlertValue = 10;
        Assert.True((await svc.Save(disabledPair)).IsOk);
    }

    [Fact]
    public async Task Single_expiry_date_is_saved_on_the_product()
    {
        var product = Carton("Single expiry tea", "417", "418");
        product.ExpiryEnabled = true;
        product.SingleExpiryDate = new DateOnly(2028, 11, 23);

        var svc = Svc<ProductDataServices>();
        var saved = await svc.Save(product);
        Assert.True(saved.IsOk, saved.ToString());
        var loaded = (await svc.Get(saved.Value))!;

        Assert.Equal(ExpiryMode.Single, loaded.ExpiryMode);
        Assert.Equal(new DateOnly(2028, 11, 23), loaded.SingleExpiryDate);
    }

    [Fact]
    public async Task Expiry_batches_require_positive_quantity_and_unique_numbers()
    {
        var svc = Svc<ProductDataServices>();
        var noSingleDate = Carton("Missing expiry date", "415", "416");
        noSingleDate.ExpiryEnabled = true;
        Assert.Equal("Err_ExpiryDateRequired", (await svc.Save(noSingleDate)).Detail);

        var zero = Carton("Zero expiry batch", "421", "422");
        zero.ExpiryEnabled = true;
        zero.ExpiryMode = ExpiryMode.Multiple;
        zero.ExpiryBatches =
        [
            new ProductExpiryBatch { BatchNo = "A", ExpiryDate = new DateOnly(2028, 4, 1), AllocatedQuantity = 0 },
        ];
        Assert.Equal("Err_ExpiryQuantityPositive", (await svc.Save(zero)).Detail);

        var duplicate = Carton("Duplicate expiry batch", "431", "432");
        duplicate.ExpiryEnabled = true;
        duplicate.ExpiryMode = ExpiryMode.Multiple;
        duplicate.ExpiryBatches =
        [
            new ProductExpiryBatch { BatchNo = "A", ExpiryDate = new DateOnly(2028, 4, 1), AllocatedQuantity = 1 },
            new ProductExpiryBatch { BatchNo = "A", ExpiryDate = new DateOnly(2028, 5, 1), AllocatedQuantity = 1 },
        ];
        Assert.Equal("Err_ExpiryBatchNoDuplicate", (await svc.Save(duplicate)).Detail);
    }

    [Fact]
    public async Task Disabled_expiry_settings_do_not_persist_batch_data()
    {
        var product = Carton("Expiry disabled", "441", "442");
        product.ExpiryBatches =
        [
            new ProductExpiryBatch { BatchNo = "ignored", AllocatedQuantity = 0 },
        ];

        var svc = Svc<ProductDataServices>();
        var saved = await svc.Save(product);
        Assert.True(saved.IsOk, saved.ToString());
        var loaded = (await svc.Get(saved.Value))!;
        Assert.False(loaded.ExpiryEnabled);
        Assert.Empty(loaded.ExpiryBatches);
    }

    [Fact]
    public async Task Unit_name_suggestions_can_be_added_and_duplicates_are_rejected()
    {
        var svc = Svc<ProductUnitNameDataServices>();
        var created = await svc.Save("bundle");
        Assert.True(created.IsOk, created.ToString());
        Assert.Contains((await svc.List()).Select(x => x.Name), x => x == "bundle");
        Assert.Equal(ResultCode.Duplicate, (await svc.Save("bundle")).Code);
    }

    [Fact]
    public async Task Product_stock_summary_returns_selected_warehouse_quantity_and_average_cost()
    {
        var product = new Product
        {
            Name = "Stocked item",
            Units =
            [
                new ProductUnit
                {
                    Name = "piece", Factor = 1, IsBase = true,
                    Prices =
                    [
                        new ProductPrice { PriceKind = ProductPriceKind.Purchase, PriceLevel = PriceLevel.Retail,
                            Currency = Currency.IQD, Value = 1000 },
                        new ProductPrice { PriceKind = ProductPriceKind.Sale, PriceLevel = PriceLevel.Retail,
                            Currency = Currency.IQD, Value = 1500 },
                    ],
                },
            ],
        };
        var products = Svc<ProductDataServices>();
        var saved = await products.Save(product);
        Assert.True(saved.IsOk, saved.ToString());
        var loaded = (await products.Get(saved.Value))!;
        var warehouse = (await Svc<WarehouseDataServices>().List(includeInactive: false,
            kind: WarehouseKind.Sellable)).First();
        var opening = await Svc<DocumentService>().SaveDraft(new Document
        {
            Type = DocumentType.OpeningStock,
            Date = DateOnly.FromDateTime(DateTime.Today),
            WarehouseId = warehouse.Id,
            Currency = Currency.IQD,
            Lines =
            [
                new DocumentLine
                {
                    ProductId = loaded.Id, UnitId = loaded.Units.Single().Id, Quantity = 3, Price = 1000,
                },
            ],
        });
        Assert.True(opening.IsOk, opening.ToString());
        var documents = Svc<DocumentService>();
        Assert.True((await documents.Post(opening.Value, Guid.NewGuid().ToString("N"))).IsOk);

        var supplier = await Svc<AccountDataServices>().Save(new Account
        {
            Name = "Cost summary supplier",
            Kind = AccountKind.Supplier,
        });
        Assert.True(supplier.IsOk, supplier.ToString());
        var purchase = await documents.SaveDraft(new Document
        {
            Type = DocumentType.Purchase,
            Date = DateOnly.FromDateTime(DateTime.Today),
            AccountId = supplier.Value,
            WarehouseId = warehouse.Id,
            Currency = Currency.IQD,
            Lines =
            [
                new DocumentLine
                {
                    ProductId = loaded.Id, UnitId = loaded.Units.Single().Id, Quantity = 2, Price = 1300,
                },
            ],
        });
        Assert.True(purchase.IsOk, purchase.ToString());
        Assert.True((await documents.Post(purchase.Value, Guid.NewGuid().ToString("N"))).IsOk);

        var state = await products.GetStockState(loaded.Id, warehouse.Id);
        Assert.True(state.HasMovements);
        Assert.Equal(5m, state.Quantity);
        Assert.Equal(1120m, state.AverageCost);
        Assert.Equal(1300m, state.LastPurchaseCost);
        var row = (await products.Search(text: loaded.Name, warehouseId: warehouse.Id)).Single();
        Assert.Equal(warehouse.Name, row.WarehouseName);
        Assert.Equal(5m, row.Quantity);
    }

    [Fact]
    public async Task Packaged_product_is_limited_to_three_units()
    {
        var product = new Product
        {
            Name = "Tea",
            Kind = ProductKind.Packaged,
            Units =
            [
                new ProductUnit { Name = "bundle", Factor = 80 },
                new ProductUnit { Name = "box", Factor = 20 },
                new ProductUnit { Name = "small-pack", Factor = 5 },
                new ProductUnit { Name = "piece", Factor = 1, IsBase = true },
            ],
        };

        var result = await Svc<ProductDataServices>().Save(product);
        Assert.Equal("Err_PackagingLevels", result.Detail);
    }

    [Fact]
    public async Task Editing_a_card_removes_one_packaging_and_adds_another()
    {
        var svc = Svc<ProductDataServices>();
        var id = (await svc.Save(Carton("Tea", "111", "112"))).Value;
        var card = (await svc.Get(id))!;
        card.Units.RemoveAll(u => u.Name == "carton");
        card.Units.Add(new ProductUnit { Name = "box", Factor = 6, Barcode = "113",
            Prices = [new ProductPrice { PriceLevel = PriceLevel.Retail, Currency = Currency.IQD, Value = 7000 }] });
        Assert.True((await svc.Save(card)).IsOk);

        var after = (await svc.Get(id))!;
        Assert.Equal(["box", "piece"], after.Units.Select(u => u.Name).Order().ToArray());
        Assert.Equal(6, after.Units.Single(u => u.Name == "box").Factor);
        Assert.Equal(7000, after.Units.Single(u => u.Name == "box").Prices.Single().Value);
        Assert.NotNull(await svc.FindByBarcode("113"));
        Assert.Null(await svc.FindByBarcode("112"));
    }

    [Fact]
    public async Task Base_flag_moves_between_packagings_in_both_directions()
    {
        var svc = Svc<ProductDataServices>();
        var id = (await svc.Save(Carton("Tea", "111", "112"))).Value;

        async Task MoveBaseTo(string unitName)
        {
            var card = (await svc.Get(id))!;
            foreach (var u in card.Units)
            {
                u.IsBase = u.Name == unitName;
                u.Factor = u.IsBase ? 1 : 12;
            }
            var r = await svc.Save(card);
            Assert.True(r.IsOk, r.ToString());
            Assert.Equal(unitName, (await svc.Get(id))!.Units.Single(u => u.IsBase).Name);
        }

        await MoveBaseTo("carton"); // to the later row
        await MoveBaseTo("piece");  // and back to the earlier row
    }

    [Fact]
    public async Task Carton_barcode_resolves_to_packaging_with_its_factor()
    {
        var svc = Svc<ProductDataServices>();
        await svc.Save(Carton("Tea", "111", "112"));
        var hit = await svc.FindByBarcode("112");
        Assert.NotNull(hit);
        Assert.Equal("Tea", hit.ProductName);
        Assert.Equal(12, hit.Factor);
        Assert.Null(await svc.FindByBarcode("999"));
    }
}

public class ReferencedDeleteTests : DbTest
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SignInAsAdmin();
    }

    [Fact]
    public async Task Group_used_by_a_product_cannot_be_deleted_but_can_be_deactivated()
    {
        var groups = Svc<GroupDataServices>();
        var gid = (await groups.Save(new ProductGroup { Name = "Drinks" })).Value;
        Assert.True((await Svc<ProductDataServices>().Save(new Product
        {
            Name = "Cola", GroupId = gid, Units = [new ProductUnit { Name = "can", Factor = 1, IsBase = true }],
        })).IsOk);

        Assert.Equal(ResultCode.InUse, (await groups.Delete(gid)).Code);
        Assert.True((await groups.Save(new ProductGroup { Id = gid, Name = "Drinks", IsActive = false })).IsOk);
    }

    [Fact]
    public async Task System_accounts_cannot_be_deleted_deactivated_or_rekinded()
    {
        var accounts = Svc<AccountDataServices>();
        var inventory = (await accounts.GetBySystemCode(SystemAccounts.Inventory))!;
        Assert.Equal(ResultCode.Rejected, (await accounts.Delete(inventory.Id)).Code);
        inventory.IsActive = false;
        Assert.Equal(ResultCode.Rejected, (await accounts.Save(inventory)).Code);
        inventory.IsActive = true;
        inventory.Kind = AccountKind.Expense;
        Assert.Equal(ResultCode.Rejected, (await accounts.Save(inventory)).Code);
        inventory.Kind = AccountKind.System;
        inventory.Name = "Stock value";
        Assert.True((await accounts.Save(inventory)).IsOk); // rename only
    }

    [Fact]
    public async Task Default_warehouse_moves_in_one_step_and_system_warehouses_are_protected()
    {
        var wh = Svc<WarehouseDataServices>();
        var id = (await wh.Save(new Warehouse { Name = "Shop 2", Kind = WarehouseKind.Sellable, IsDefault = true })).Value;
        var all = await wh.List();
        Assert.Single(all, w => w.IsDefault);
        Assert.Equal(id, all.Single(w => w.IsDefault).Id);

        var damaged = all.Single(w => w.SystemCode == SystemWarehouses.Damaged);
        Assert.Equal(ResultCode.Rejected, (await wh.Delete(damaged.Id)).Code);
        damaged.IsActive = false;
        Assert.Equal("Err_LastDamagedWarehouse", (await wh.Save(damaged)).Detail);
        Assert.Equal(ResultCode.Rejected, (await wh.Delete(id)).Code); // the default cannot be deleted
    }

    [Fact]
    public async Task Last_active_damaged_warehouse_cannot_be_deleted()
    {
        var wh = Svc<WarehouseDataServices>();
        var spareId = (await wh.Save(new Warehouse { Name = "Damaged 2", Kind = WarehouseKind.Damaged })).Value;
        var system = (await wh.List()).Single(w => w.SystemCode == SystemWarehouses.Damaged);
        system.IsActive = false;
        Assert.True((await wh.Save(system)).IsOk); // allowed while "Damaged 2" is active
        Assert.Equal("Err_LastDamagedWarehouse", (await wh.Delete(spareId)).Detail);
    }
}

/// <summary>Analysis phase 1 completion criterion: create a product, supplier, customer and cash box, then find them.</summary>
public class PhaseOneCriterionTests : DbTest
{
    [Fact]
    public async Task Create_product_supplier_customer_cashbox_and_search()
    {
        await SignInAsAdmin();
        var products = Svc<ProductDataServices>();
        var accounts = Svc<AccountDataServices>();

        Assert.True((await products.Save(new Product
        {
            Name = "Green tea 500g",
            Units = [new ProductUnit { Name = "piece", Factor = 1, IsBase = true, Barcode = "6281000000017" }],
        })).IsOk);
        Assert.True((await accounts.Save(new Account { Name = "Baghdad Trading", Kind = AccountKind.Supplier, Phone = "07701234567" })).IsOk);
        Assert.True((await accounts.Save(new Account { Name = "Ali Hassan", Kind = AccountKind.Customer, DefaultPriceLevel = PriceLevel.Retail })).IsOk);
        Assert.True((await accounts.Save(new Account { Name = "Main cash", Kind = AccountKind.CashBox })).IsOk);

        Assert.Single(await products.Search("tea"));
        Assert.Single(await products.Search("6281000000017"));
        Assert.Single(await accounts.List(AccountKind.Supplier, "Baghdad"));
        Assert.Single(await accounts.List(null, "07701")); // search by phone
        Assert.Single(await accounts.List(AccountKind.Customer, "Ali"));
        Assert.Single(await accounts.List(AccountKind.CashBox, "Main"));
    }
}
