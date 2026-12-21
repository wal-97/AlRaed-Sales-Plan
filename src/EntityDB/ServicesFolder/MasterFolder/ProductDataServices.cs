using System.Data;
using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.MasterFolder;

public sealed record ProductRow(int Id, string Name, ProductKind Kind, string? GroupName, string? CompanyName,
    string BaseUnit, string? Barcodes, bool IsActive, string? WarehouseName, decimal Quantity);

/// <summary>A product as the cashier's tiles show it: its base packaging, that packaging's sale price, and the stock in base units.</summary>
public sealed record CatalogItem(int Id, string Name, int? GroupId, string? GroupName, int UnitId, string UnitName, decimal Price,
    decimal Quantity, ProductKind Kind, string? Barcodes);

public sealed record BarcodeHit(int ProductId, string ProductName, int UnitId, string UnitName, decimal Factor);
public sealed record ProductStockState(bool HasMovements, decimal Quantity, decimal AverageCost, decimal? LastPurchaseCost);
public sealed record SaleReturnItemRow(Product Product, decimal Quantity, string? WarehouseName, decimal PurchasePrice, decimal SalePrice);

public sealed class ProductDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<ProductRow>> Search(string? text = null, int? groupId = null, int? companyId = null,
        bool includeInactive = true, int take = 500, int? warehouseId = null)
    {
        using var db = factory.Create();
        var q = db.Products.AsNoTracking();
        if (!includeInactive) q = q.Where(p => p.IsActive);
        if (groupId is not null) q = q.Where(p => p.GroupId == groupId);
        if (companyId is not null) q = q.Where(p => p.CompanyId == companyId);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var s = text.Trim();
            q = q.Where(p => p.Name.Contains(s) || p.Units.Any(u => u.Barcode == s));
        }
        var rows = await q.OrderBy(p => p.Name).Take(take).Select(p => new
        {
            p.Id, p.Name, p.Kind, Group = p.Group!.Name, Company = p.Company!.Name, p.IsActive,
            Base = p.Units.Where(u => u.IsBase).Select(u => u.Name).FirstOrDefault(),
            Codes = p.Units.Where(u => u.Barcode != null).Select(u => u.Barcode!).ToList(),
        }).ToListAsync();
        var productIds = rows.Select(r => r.Id).ToList();
        var balances = db.StockBalances.AsNoTracking().Where(b => productIds.Contains(b.ProductId));
        if (warehouseId is not null) balances = balances.Where(b => b.WarehouseId == warehouseId);
        var quantities = await balances.GroupBy(b => b.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(b => b.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity);
        var warehouseName = warehouseId is int selectedWarehouse
            ? await db.Warehouses.Where(w => w.Id == selectedWarehouse).Select(w => w.Name).SingleOrDefaultAsync()
            : null;
        return rows.Select(r => new ProductRow(r.Id, r.Name, r.Kind, r.Group, r.Company, r.Base ?? "",
            r.Codes.Count == 0 ? null : string.Join(" | ", r.Codes), r.IsActive, warehouseName,
            quantities.GetValueOrDefault(r.Id))).ToList();
    }

    /// <summary>
    /// The active products for the cashier's tiles, in one query: each with its base packaging, that packaging's sale price
    /// at the level and currency asked, and its stock in the warehouse (all warehouses when none is given).
    /// </summary>
    [Exempt("read-only lookup")]
    public async Task<List<CatalogItem>> SaleCatalog(int? warehouseId, Currency currency, PriceLevel level, int take = 1000)
    {
        using var db = factory.Create();
        var rows = await db.Products.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Name).Take(take).Select(p => new
        {
            p.Id, p.Name, p.GroupId, Group = p.Group!.Name, p.Kind,
            Unit = p.Units.Where(u => u.IsBase).Select(u => new
            {
                u.Id, u.Name,
                Price = u.Prices.Where(x => x.PriceKind == ProductPriceKind.Sale && x.PriceLevel == level && x.Currency == currency)
                    .Select(x => (decimal?)x.Value).FirstOrDefault(),
            }).FirstOrDefault(),
            Codes = p.Units.Where(u => u.Barcode != null).Select(u => u.Barcode!).ToList(),
        }).ToListAsync();
        var ids = rows.Select(r => r.Id).ToList();
        var balances = db.StockBalances.AsNoTracking().Where(b => ids.Contains(b.ProductId));
        if (warehouseId is not null) balances = balances.Where(b => b.WarehouseId == warehouseId);
        var quantities = await balances.GroupBy(b => b.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(b => b.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity);
        return rows.Where(r => r.Unit is not null).Select(r => new CatalogItem(r.Id, r.Name, r.GroupId, r.Group, r.Unit!.Id, r.Unit.Name,
            r.Unit.Price ?? 0, quantities.GetValueOrDefault(r.Id), r.Kind, r.Codes.Count == 0 ? null : string.Join(" ", r.Codes))).ToList();
    }

    [Exempt("read-only return-item lookup")]
    public async Task<List<SaleReturnItemRow>> SearchSaleReturnItems(string text, int? warehouseId, Currency currency,
        PriceLevel priceLevel, int take = 30)
    {
        using var db = factory.Create();
        var term = text.Trim();
        if (term.Length == 0) return [];
        var products = await db.Products.AsNoTracking()
            .Where(p => p.IsActive && (p.Name.Contains(term) || p.Units.Any(u => u.IsActive && u.Barcode == term)))
            .Include(p => p.Units.Where(u => u.IsActive)).ThenInclude(u => u.Prices)
            .OrderBy(p => p.Name).Take(Math.Clamp(take, 1, 100)).ToListAsync();
        var ids = products.Select(p => p.Id).ToList();
        var balances = db.StockBalances.AsNoTracking().Where(b => ids.Contains(b.ProductId));
        if (warehouseId is int selectedWarehouse) balances = balances.Where(b => b.WarehouseId == selectedWarehouse);
        var quantities = await balances.GroupBy(b => b.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(b => b.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity);
        var warehouseName = warehouseId is int warehouse
            ? await db.Warehouses.Where(w => w.Id == warehouse).Select(w => w.Name).SingleOrDefaultAsync()
            : null;

        return products.Select(product =>
        {
            var unit = product.Units.FirstOrDefault(u => u.IsBase) ?? product.Units.FirstOrDefault();
            var prices = unit?.Prices ?? [];
            var purchasePrice = prices.FirstOrDefault(p => p.PriceKind == ProductPriceKind.Purchase && p.Currency == currency)?.Value ?? 0;
            var salePrice = prices.FirstOrDefault(p => p.PriceKind == ProductPriceKind.Sale
                && p.PriceLevel == priceLevel && p.Currency == currency)?.Value ?? 0;
            return new SaleReturnItemRow(product, quantities.GetValueOrDefault(product.Id), warehouseName, purchasePrice, salePrice);
        }).ToList();
    }

    [Exempt("read-only lookup")]
    public async Task<Product?> Get(int id)
    {
        using var db = factory.Create();
        return await db.Products.AsNoTracking()
            .Include(p => p.Units.OrderByDescending(u => u.IsBase).ThenBy(u => u.Factor)).ThenInclude(u => u.Prices)
            .Include(p => p.ExpiryBatches.OrderBy(b => b.Id))
            .Include(p => p.Image)
            .SingleOrDefaultAsync(p => p.Id == id);
    }

    /// <summary>Finds the active packaging that owns a barcode.</summary>
    [Exempt("read-only lookup")]
    public async Task<BarcodeHit?> FindByBarcode(string barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return null;
        using var db = factory.Create();
        var code = barcode.Trim();
        return await db.ProductUnits.AsNoTracking()
            .Where(u => u.IsActive && u.Barcode == code)
            .Select(u => new BarcodeHit(u.ProductId, u.Product!.Name, u.Id, u.Name, u.Factor))
            .SingleOrDefaultAsync();
    }

    [Exempt("read-only stock summary")]
    public async Task<ProductStockState> GetStockState(int productId, int? warehouseId = null)
    {
        using var db = factory.Create();
        var hasMovements = await db.StockMovements.AnyAsync(m => m.ProductId == productId);
        var balances = db.StockBalances.Where(b => b.ProductId == productId);
        if (warehouseId is not null) balances = balances.Where(b => b.WarehouseId == warehouseId);
        var quantity = await balances.SumAsync(b => (decimal?)b.Quantity) ?? 0;
        var value = await balances.SumAsync(b => (decimal?)b.Value) ?? 0;
        var lastPurchaseCost = await db.DocumentLines.Where(x => x.ProductId == productId)
            .Join(db.Documents.Where(x => x.Type == DocumentType.Purchase && x.Status == DocumentStatus.Posted),
                line => line.DocumentId, document => document.Id,
                (line, document) => new { line.UnitCost, lineId = line.Id, document.Date, documentId = document.Id })
            .OrderByDescending(x => x.Date).ThenByDescending(x => x.documentId).ThenByDescending(x => x.lineId)
            .Select(x => (decimal?)x.UnitCost).FirstOrDefaultAsync();
        return new ProductStockState(hasMovements, quantity, quantity == 0 ? 0 : value / quantity, lastPurchaseCost);
    }

    /// <summary>
    /// Saves the product card (product + packagings + prices) in one transaction. The stored card is loaded
    /// and the difference applied (add / update / delete) rather than attaching the whole graph.
    /// </summary>
    [Requires(Permissions.ProductsManage)]
    public async Task<Result<int>> Save(Product input)
    {
        ctx.Require(Permissions.ProductsManage);
        var invalid = Validate(input);
        if (invalid is not null) return Result<int>.From(invalid);

        try
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

            Product p;
            if (input.Id == 0)
            {
                p = new Product();
                db.Products.Add(p);
            }
            else
            {
                var found = await db.Products.Include(x => x.Units).ThenInclude(u => u.Prices)
                    .Include(x => x.ExpiryBatches).Include(x => x.Image).SingleOrDefaultAsync(x => x.Id == input.Id);
                if (found is null) return Result<int>.Fail(ResultCode.NotFound);
                if (input.Kind == ProductKind.Service && await db.StockMovements.AnyAsync(m => m.ProductId == found.Id))
                    return Result<int>.Fail(ResultCode.Rejected, "Err_ServiceHasStock");
                p = found;
            }

            // Barcodes owned by another product's active packaging.
            var codes = input.Units.Where(u => u.IsActive && u.Barcode != null).Select(u => u.Barcode!).ToList();
            if (codes.Count > 0)
            {
                var clash = await db.ProductUnits.Where(u => u.IsActive && u.ProductId != p.Id && codes.Contains(u.Barcode!))
                    .Select(u => new { u.Barcode, Owner = u.Product!.Name }).FirstOrDefaultAsync();
                if (clash is not null) return Result<int>.Fail(ResultCode.Duplicate, "Err_BarcodeOwned", $"{clash.Barcode}|{clash.Owner}");
            }

            // Moving the base flag to another packaging: clear the old base first. The filtered unique
            // index allows one base unit per product after every statement, and EF does not order the
            // two updates for it (same idea as the default warehouse).
            var newBase = input.Units.Single(u => u.IsBase);
            var oldBase = p.Units.FirstOrDefault(u => u.IsBase);
            var preClear = false;
            if (oldBase is not null && oldBase.Id != newBase.Id)
            {
                oldBase.IsBase = false;
                preClear = true;
            }
            // Same for barcodes: a stored packaging whose barcode changes, is deactivated or removed releases it
            // first, so swapping two barcodes or handing one to another packaging does not trip the unique index.
            foreach (var stored in p.Units.Where(u => u.Barcode != null))
            {
                var incoming = input.Units.FirstOrDefault(u => u.Id == stored.Id);
                if (incoming is null || !incoming.IsActive || incoming.Barcode != stored.Barcode)
                {
                    stored.Barcode = null;
                    preClear = true;
                }
            }
            if (preClear) await db.SaveChangesAsync();

            p.Name = input.Name.Trim();
            p.Kind = input.Kind;
            p.GroupId = input.GroupId;
            p.CompanyId = input.CompanyId;
            p.CostCurrency = input.CostCurrency;
            p.SaleCurrency = input.SaleCurrency;
            p.CostMethod = input.CostMethod;
            p.TrackBatches = input.TrackBatches;
            p.ShowInCashier = input.ShowInCashier;
            p.IsActive = input.IsActive;
            p.Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
            p.ExpiryEnabled = input.ExpiryEnabled;
            p.ExpiryAlertDays = input.ExpiryAlertDays;
            p.ExpiryMode = input.ExpiryMode;
            p.ExpiryBatchType = input.ExpiryBatchType;
            p.ExpiryDateFormat = input.ExpiryDateFormat;
            p.ExpiryWithdrawalMethod = input.ExpiryWithdrawalMethod;
            p.SingleExpiryDate = input.SingleExpiryDate;
            p.MinimumQuantityAlertEnabled = input.MinimumQuantityAlertEnabled;
            p.MinimumQuantityAlertValue = input.MinimumQuantityAlertValue;
            p.MaximumQuantityAlertEnabled = input.MaximumQuantityAlertEnabled;
            p.MaximumQuantityAlertValue = input.MaximumQuantityAlertValue;
            p.SafetyStockAlertEnabled = input.SafetyStockAlertEnabled;
            p.SafetyStockAlertValue = input.SafetyStockAlertValue;
            p.StagnationAlertEnabled = input.StagnationAlertEnabled;
            p.StagnationAlertDays = input.StagnationAlertDays;
            p.MonthlySalesTargetEnabled = input.MonthlySalesTargetEnabled;
            p.MonthlySalesTargetValue = input.MonthlySalesTargetValue;

            // The card always sends its picture: none means removed. Unchanged bytes produce no UPDATE.
            if (input.Image is null)
            {
                if (p.Image is not null) db.ProductImages.Remove(p.Image);
            }
            else if (p.Image is null) p.Image = new ProductImage { Data = input.Image.Data };
            else p.Image.Data = input.Image.Data;

            // Packagings removed from the card.
            var keepIds = input.Units.Where(u => u.Id != 0).Select(u => u.Id).ToHashSet();
            foreach (var gone in p.Units.Where(u => !keepIds.Contains(u.Id)).ToList())
            {
                db.ProductPrices.RemoveRange(gone.Prices);
                db.ProductUnits.Remove(gone);
            }

            foreach (var iu in input.Units)
            {
                ProductUnit u;
                if (iu.Id == 0)
                {
                    u = new ProductUnit();
                    p.Units.Add(u);
                }
                else
                {
                    var existing = p.Units.SingleOrDefault(x => x.Id == iu.Id);
                    if (existing is null) return Result<int>.Fail(ResultCode.NotFound);
                    u = existing;
                }
                u.Name = iu.Name.Trim();
                u.Factor = iu.Factor;
                u.Barcode = iu.Barcode;
                u.IsBase = iu.IsBase;
                u.IsActive = iu.IsActive;

                foreach (var gonePrice in u.Prices.Where(x => !iu.Prices.Any(ip => ip.PriceKind == x.PriceKind
                    && ip.PriceLevel == x.PriceLevel && ip.Currency == x.Currency)).ToList())
                    db.ProductPrices.Remove(gonePrice);
                foreach (var ip in iu.Prices)
                {
                    var price = u.Prices.FirstOrDefault(x => x.PriceKind == ip.PriceKind && x.PriceLevel == ip.PriceLevel
                        && x.Currency == ip.Currency && db.Entry(x).State != EntityState.Deleted);
                    if (price is null) u.Prices.Add(price = new ProductPrice
                    {
                        PriceKind = ip.PriceKind, PriceLevel = ip.PriceLevel, Currency = ip.Currency,
                    });
                    price.Value = ip.Value;
                    price.IsManual = ip.IsManual;
                }
            }

            var expiryBatchPreClear = false;
            foreach (var stored in p.ExpiryBatches.Where(b => b.BatchNo is not null))
            {
                var incoming = input.ExpiryBatches.FirstOrDefault(b => b.Id == stored.Id);
                if (incoming is null || !string.Equals(stored.BatchNo, incoming.BatchNo, StringComparison.Ordinal))
                {
                    stored.BatchNo = null;
                    expiryBatchPreClear = true;
                }
            }
            if (expiryBatchPreClear) await db.SaveChangesAsync();

            var keepExpiryBatchIds = input.ExpiryBatches.Where(b => b.Id != 0).Select(b => b.Id).ToHashSet();
            foreach (var gone in p.ExpiryBatches.Where(b => !keepExpiryBatchIds.Contains(b.Id)).ToList())
                db.ProductExpiryBatches.Remove(gone);
            foreach (var incoming in input.ExpiryBatches)
            {
                ProductExpiryBatch batch;
                if (incoming.Id == 0)
                {
                    batch = new ProductExpiryBatch();
                    p.ExpiryBatches.Add(batch);
                }
                else
                {
                    var existing = p.ExpiryBatches.SingleOrDefault(b => b.Id == incoming.Id);
                    if (existing is null) return Result<int>.Fail(ResultCode.NotFound);
                    batch = existing;
                }
                batch.BatchNo = incoming.BatchNo;
                batch.ExpiryDate = incoming.ExpiryDate;
                batch.AllocatedQuantity = incoming.AllocatedQuantity;
            }

            var r = await Persist.Save(db, "Err_BarcodeDuplicate");
            if (!r.IsOk) return Result<int>.From(r);
            await tx.CommitAsync();
            return Result<int>.Ok(p.Id);
        }
        catch (Exception ex) when (SqlErrors.IsUnique(ex))
        {
            var detail = SqlErrors.IsUniqueIndex(ex, "IX_ProductExpiryBatches_ProductId_BatchNo")
                ? "Err_ExpiryBatchNoDuplicate" : "Err_BarcodeDuplicate";
            return Result<int>.Fail(ResultCode.Duplicate, detail);
        }
        catch (Exception ex) when (SqlErrors.IsDeadlock(ex))
        {
            return Result<int>.Fail(ResultCode.Conflict, "Err_TryAgain");
        }
        catch (Exception ex) when (SqlErrors.IsTruncation(ex))
        {
            return Result<int>.Fail(ResultCode.Invalid, "Err_TooLong");
        }
    }

    /// <summary>Deletes a product with its packagings and prices; rejected if anything else references it.</summary>
    [Requires(Permissions.ProductsManage)]
    public async Task<Result> Delete(int id)
    {
        ctx.Require(Permissions.ProductsManage);
        using var db = factory.Create();
        await using var tx = await db.Database.BeginTransactionAsync();
        var p = await db.Products.Include(x => x.Units).ThenInclude(u => u.Prices)
            .Include(x => x.ExpiryBatches).Include(x => x.Image).SingleOrDefaultAsync(x => x.Id == id);
        if (p is null) return Result.Fail(ResultCode.NotFound);
        if (p.Image is not null) db.ProductImages.Remove(p.Image);
        db.ProductPrices.RemoveRange(p.Units.SelectMany(u => u.Prices));
        db.ProductUnits.RemoveRange(p.Units);
        db.ProductExpiryBatches.RemoveRange(p.ExpiryBatches);
        db.Products.Remove(p);
        var r = await Persist.Save(db);
        if (r.IsOk) await tx.CommitAsync();
        return r;
    }

    /// <summary>Upper bound for a stored picture; the card scales pictures well below it.</summary>
    public const int MaxImageBytes = 2 * 1024 * 1024;

    private static Result? Validate(Product? p)
    {
        if (p is null || string.IsNullOrWhiteSpace(p.Name)) return Result.Fail(ResultCode.Invalid, "Err_NameRequired");
        if (!Enum.IsDefined(p.Kind) || !Enum.IsDefined(p.CostCurrency)
            || !Enum.IsDefined(p.SaleCurrency) || !Enum.IsDefined(p.CostMethod))
            return Result.Fail(ResultCode.Invalid);
        if (p.Image is not null && (p.Image.Data is not { Length: > 0 } || p.Image.Data.Length > MaxImageBytes))
            return Result.Fail(ResultCode.Invalid, "Err_ProductImageInvalid");
        if (p.MinimumQuantityAlertValue < 0 || p.MaximumQuantityAlertValue < 0
            || p.SafetyStockAlertValue < 0 || p.StagnationAlertDays < 0 || p.MonthlySalesTargetValue < 0)
            return Result.Fail(ResultCode.Invalid, "Err_AlertValueInvalid");
        if (p.MinimumQuantityAlertEnabled && p.MaximumQuantityAlertEnabled
            && p.MaximumQuantityAlertValue <= p.MinimumQuantityAlertValue)
            return Result.Fail(ResultCode.Invalid, "Err_AlertMaximumGreaterThanMinimum");
        if (p.MinimumQuantityAlertEnabled && p.SafetyStockAlertEnabled
            && p.SafetyStockAlertValue > p.MinimumQuantityAlertValue)
            return Result.Fail(ResultCode.Invalid, "Err_AlertSafetyAtMostMinimum");
        p.ExpiryBatches ??= [];
        if (!p.ExpiryEnabled)
        {
            p.ExpiryAlertDays = 0;
            p.ExpiryMode = ExpiryMode.Single;
            p.ExpiryBatchType = ExpiryBatchType.ExpiryAndBatchNumber;
            p.ExpiryDateFormat = ExpiryDateFormat.YearMonthDay;
            p.ExpiryWithdrawalMethod = ExpiryWithdrawalMethod.ManualSelection;
            p.SingleExpiryDate = null;
            p.ExpiryBatches.Clear();
        }
        else
        {
            if (p.ExpiryAlertDays < 0) return Result.Fail(ResultCode.Invalid, "Err_ExpiryAlertDays");
            if (!Enum.IsDefined(p.ExpiryMode) || !Enum.IsDefined(p.ExpiryBatchType)
                || !Enum.IsDefined(p.ExpiryDateFormat) || !Enum.IsDefined(p.ExpiryWithdrawalMethod))
                return Result.Fail(ResultCode.Invalid);
            if (p.ExpiryMode == ExpiryMode.Single)
            {
                if (p.SingleExpiryDate is null) return Result.Fail(ResultCode.Invalid, "Err_ExpiryDateRequired");
                p.ExpiryBatches.Clear();
            }
            else
            {
                p.SingleExpiryDate = null;
                var needsBatchNo = p.ExpiryBatchType is ExpiryBatchType.BatchNumberOnly or ExpiryBatchType.ExpiryAndBatchNumber;
                var needsExpiryDate = p.ExpiryBatchType is ExpiryBatchType.ExpiryDateOnly or ExpiryBatchType.ExpiryAndBatchNumber;
                foreach (var batch in p.ExpiryBatches)
                {
                    batch.BatchNo = string.IsNullOrWhiteSpace(batch.BatchNo) ? null : batch.BatchNo.Trim();
                    if (batch.AllocatedQuantity <= 0) return Result.Fail(ResultCode.Invalid, "Err_ExpiryQuantityPositive");
                    if (needsBatchNo != (batch.BatchNo is not null))
                        return Result.Fail(ResultCode.Invalid, "Err_ExpiryBatchNoRequired");
                    if (needsExpiryDate != (batch.ExpiryDate is not null))
                        return Result.Fail(ResultCode.Invalid, "Err_ExpiryDateRequired");
                    if (batch.ExpiryDate is DateOnly date
                        && (p.ExpiryDateFormat == ExpiryDateFormat.Year && (date.Month != 1 || date.Day != 1)
                            || p.ExpiryDateFormat == ExpiryDateFormat.YearMonth && date.Day != 1))
                        return Result.Fail(ResultCode.Invalid, "Err_ExpiryDateFormat");
                }
                if (p.ExpiryBatches.Where(b => b.BatchNo is not null)
                    .GroupBy(b => b.BatchNo!, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                    return Result.Fail(ResultCode.Duplicate, "Err_ExpiryBatchNoDuplicate");
            }
        }
        p.Units ??= [];
        if (p.Units.Count == 0 || p.Units.Count(u => u.IsBase) != 1) return Result.Fail(ResultCode.Invalid, "Err_OneBaseUnit");

        foreach (var u in p.Units)
        {
            u.Barcode = string.IsNullOrWhiteSpace(u.Barcode) ? null : u.Barcode.Trim();
            u.Prices ??= [];
            if (string.IsNullOrWhiteSpace(u.Name)) return Result.Fail(ResultCode.Invalid, "Err_UnitNameRequired");
            if (u.Factor <= 0) return Result.Fail(ResultCode.Invalid, "Err_FactorPositive");
            if (u.IsBase && u.Factor != 1) return Result.Fail(ResultCode.Invalid, "Err_BaseFactorOne");
            if (u.IsBase && !u.IsActive) return Result.Fail(ResultCode.Invalid, "Err_BaseMustBeActive");
            if (u.Prices.Any(x => x.Value < 0 || !Enum.IsDefined(x.PriceKind) || !Enum.IsDefined(x.PriceLevel) || !Enum.IsDefined(x.Currency)))
                return Result.Fail(ResultCode.Invalid, "Err_PriceInvalid");
            if (u.Prices.Any(x => x.PriceKind == ProductPriceKind.Purchase && x.PriceLevel != PriceLevel.Retail))
                return Result.Fail(ResultCode.Invalid, "Err_PriceInvalid");
            if (u.Prices.GroupBy(x => (x.PriceKind, x.PriceLevel, x.Currency)).Any(g => g.Count() > 1))
                return Result.Fail(ResultCode.Invalid, "Err_PriceRepeated");
        }
        if (p.Kind == ProductKind.Packaged
            && (p.Units.Count > 3 || p.Units.Where(u => !u.IsBase).Any(u => u.Factor <= 1)
                || p.Units.GroupBy(u => u.Factor).Any(g => g.Count() > 1)))
            return Result.Fail(ResultCode.Invalid, "Err_PackagingLevels");
        if (p.Units.GroupBy(u => u.Name.Trim()).Any(g => g.Count() > 1)) return Result.Fail(ResultCode.Invalid, "Err_UnitNameRepeated");

        var dup = p.Units.Where(u => u.IsActive && u.Barcode != null).GroupBy(u => u.Barcode).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) return Result.Fail(ResultCode.Duplicate, "Err_BarcodeDuplicate");
        return null;
    }
}
