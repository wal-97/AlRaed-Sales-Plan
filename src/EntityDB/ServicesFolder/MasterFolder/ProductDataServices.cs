using System.Data;
using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.MasterFolder;

public sealed record ProductRow(int Id, string Name, ProductKind Kind, string? GroupName, string? CompanyName,
    string BaseUnit, string? Barcodes, bool IsActive);

public sealed record BarcodeHit(int ProductId, string ProductName, int UnitId, string UnitName, decimal Factor);

public sealed class ProductDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<ProductRow>> Search(string? text = null, int? groupId = null, int? companyId = null,
        bool includeInactive = true, int take = 500)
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
        return rows.Select(r => new ProductRow(r.Id, r.Name, r.Kind, r.Group, r.Company, r.Base ?? "",
            r.Codes.Count == 0 ? null : string.Join(" | ", r.Codes), r.IsActive)).ToList();
    }

    [Exempt("read-only lookup")]
    public async Task<Product?> Get(int id)
    {
        using var db = factory.Create();
        return await db.Products.AsNoTracking()
            .Include(p => p.Units.OrderByDescending(u => u.IsBase).ThenBy(u => u.Factor)).ThenInclude(u => u.Prices)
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
                var found = await db.Products.Include(x => x.Units).ThenInclude(u => u.Prices).SingleOrDefaultAsync(x => x.Id == input.Id);
                if (found is null) return Result<int>.Fail(ResultCode.NotFound);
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
            p.TrackBatches = input.TrackBatches;
            p.ShowInCashier = input.ShowInCashier;
            p.IsActive = input.IsActive;
            p.Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();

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

                foreach (var gonePrice in u.Prices.Where(x => !iu.Prices.Any(ip => ip.PriceLevel == x.PriceLevel && ip.Currency == x.Currency)).ToList())
                    db.ProductPrices.Remove(gonePrice);
                foreach (var ip in iu.Prices)
                {
                    var price = u.Prices.FirstOrDefault(x => x.PriceLevel == ip.PriceLevel && x.Currency == ip.Currency && db.Entry(x).State != EntityState.Deleted);
                    if (price is null) u.Prices.Add(price = new ProductPrice { PriceLevel = ip.PriceLevel, Currency = ip.Currency });
                    price.Value = ip.Value;
                }
            }

            var r = await Persist.Save(db, "Err_BarcodeDuplicate");
            if (!r.IsOk) return Result<int>.From(r);
            await tx.CommitAsync();
            return Result<int>.Ok(p.Id);
        }
        catch (Exception ex) when (SqlErrors.IsUnique(ex))
        {
            return Result<int>.Fail(ResultCode.Duplicate, "Err_BarcodeDuplicate");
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
        var p = await db.Products.Include(x => x.Units).ThenInclude(u => u.Prices).SingleOrDefaultAsync(x => x.Id == id);
        if (p is null) return Result.Fail(ResultCode.NotFound);
        db.ProductPrices.RemoveRange(p.Units.SelectMany(u => u.Prices));
        db.ProductUnits.RemoveRange(p.Units);
        db.Products.Remove(p);
        var r = await Persist.Save(db);
        if (r.IsOk) await tx.CommitAsync();
        return r;
    }

    private static Result? Validate(Product? p)
    {
        if (p is null || string.IsNullOrWhiteSpace(p.Name)) return Result.Fail(ResultCode.Invalid, "Err_NameRequired");
        if (!Enum.IsDefined(p.Kind) || !Enum.IsDefined(p.CostCurrency)) return Result.Fail(ResultCode.Invalid);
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
            if (u.Prices.Any(x => x.Value < 0 || !Enum.IsDefined(x.PriceLevel) || !Enum.IsDefined(x.Currency)))
                return Result.Fail(ResultCode.Invalid, "Err_PriceInvalid");
            if (u.Prices.GroupBy(x => (x.PriceLevel, x.Currency)).Any(g => g.Count() > 1))
                return Result.Fail(ResultCode.Invalid, "Err_PriceRepeated");
        }
        if (p.Units.GroupBy(u => u.Name.Trim()).Any(g => g.Count() > 1)) return Result.Fail(ResultCode.Invalid, "Err_UnitNameRepeated");

        var dup = p.Units.Where(u => u.IsActive && u.Barcode != null).GroupBy(u => u.Barcode).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) return Result.Fail(ResultCode.Duplicate, "Err_BarcodeDuplicate");
        return null;
    }
}
