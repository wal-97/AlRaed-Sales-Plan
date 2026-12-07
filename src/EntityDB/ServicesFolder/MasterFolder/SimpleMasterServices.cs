using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.MasterFolder;

internal static class Persist
{
    /// <summary>Saves and maps database constraint violations to expected results.</summary>
    public static async Task<Result> Save(AppDbContext db, string duplicateKey = "Err_NameExists")
    {
        try
        {
            await db.SaveChangesAsync();
            return Result.Ok();
        }
        catch (Exception ex) when (Map(ex, duplicateKey) is { } mapped)
        {
            return mapped;
        }
    }

    /// <summary>
    /// Runs a whole service operation and maps expected database failures anywhere inside it
    /// (including deadlocks raised by reads in a serializable transaction) to results.
    /// </summary>
    public static async Task<Result<T>> Guard<T>(Func<Task<Result<T>>> body, string duplicateKey = "Err_NameExists")
    {
        try { return await body(); }
        catch (Exception ex) when (Map(ex, duplicateKey) is { } mapped) { return Result<T>.From(mapped); }
    }

    public static async Task<Result> Guard(Func<Task<Result>> body, string duplicateKey = "Err_NameExists")
    {
        try { return await body(); }
        catch (Exception ex) when (Map(ex, duplicateKey) is { } mapped) { return mapped; }
    }

    private static Result? Map(Exception ex, string duplicateKey) =>
        SqlErrors.IsDeadlock(ex) ? Result.Fail(ResultCode.Conflict, "Err_TryAgain")
        // The row changed under us (e.g. a draft posted while it was being saved): try again, not an unexpected error.
        : ex is DbUpdateConcurrencyException ? Result.Fail(ResultCode.Conflict, "Err_TryAgain")
        : SqlErrors.IsUnique(ex) ? Result.Fail(ResultCode.Duplicate, duplicateKey)
        : SqlErrors.IsTruncation(ex) ? Result.Fail(ResultCode.Invalid, "Err_TooLong")
        : ex is DbUpdateException du && SqlErrors.IsInUse(du) ? Result.Fail(ResultCode.InUse, "Err_InUse")
        : null;

    public static Result<int> WithId(Result r, int id) => r.IsOk ? Result<int>.Ok(id) : Result<int>.From(r);
}

public sealed class GroupDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<ProductGroup>> List(string? search = null, bool includeInactive = true)
    {
        using var db = factory.Create();
        var q = db.ProductGroups.AsNoTracking();
        if (!includeInactive) q = q.Where(x => x.IsActive);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => x.Name.Contains(search.Trim()));
        return await q.OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ToListAsync();
    }

    [Requires(Permissions.ProductsManage)]
    public async Task<Result<int>> Save(ProductGroup input)
    {
        ctx.Require(Permissions.ProductsManage);
        if (input is null || string.IsNullOrWhiteSpace(input.Name)) return Result<int>.Fail(ResultCode.Invalid, "Err_NameRequired");
        using var db = factory.Create();
        var e = input.Id == 0 ? db.ProductGroups.Add(new ProductGroup()).Entity : await db.ProductGroups.FindAsync(input.Id);
        if (e is null) return Result<int>.Fail(ResultCode.NotFound);
        e.Name = input.Name.Trim();
        e.Color = string.IsNullOrWhiteSpace(input.Color) ? "#607D8B" : input.Color.Trim();
        e.SortOrder = input.SortOrder;
        e.IsActive = input.IsActive;
        return Persist.WithId(await Persist.Save(db), e.Id);
    }

    [Requires(Permissions.ProductsManage)]
    public async Task<Result> Delete(int id)
    {
        ctx.Require(Permissions.ProductsManage);
        using var db = factory.Create();
        var e = await db.ProductGroups.FindAsync(id);
        if (e is null) return Result.Fail(ResultCode.NotFound);
        db.ProductGroups.Remove(e);
        return await Persist.Save(db);
    }
}

public sealed class CompanyDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<Company>> List(string? search = null, bool includeInactive = true)
    {
        using var db = factory.Create();
        var q = db.Companies.AsNoTracking();
        if (!includeInactive) q = q.Where(x => x.IsActive);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => x.Name.Contains(search.Trim()));
        return await q.OrderBy(x => x.Name).ToListAsync();
    }

    [Requires(Permissions.ProductsManage)]
    public async Task<Result<int>> Save(Company input)
    {
        ctx.Require(Permissions.ProductsManage);
        if (input is null || string.IsNullOrWhiteSpace(input.Name)) return Result<int>.Fail(ResultCode.Invalid, "Err_NameRequired");
        using var db = factory.Create();
        var e = input.Id == 0 ? db.Companies.Add(new Company()).Entity : await db.Companies.FindAsync(input.Id);
        if (e is null) return Result<int>.Fail(ResultCode.NotFound);
        e.Name = input.Name.Trim();
        e.IsActive = input.IsActive;
        return Persist.WithId(await Persist.Save(db), e.Id);
    }

    [Requires(Permissions.ProductsManage)]
    public async Task<Result> Delete(int id)
    {
        ctx.Require(Permissions.ProductsManage);
        using var db = factory.Create();
        var e = await db.Companies.FindAsync(id);
        if (e is null) return Result.Fail(ResultCode.NotFound);
        db.Companies.Remove(e);
        return await Persist.Save(db);
    }
}

public sealed class ProductUnitNameDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<ProductUnitName>> List()
    {
        using var db = factory.Create();
        return await db.ProductUnitNames.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
    }

    [Requires(Permissions.ProductsManage)]
    public async Task<Result<int>> Save(string name)
    {
        ctx.Require(Permissions.ProductsManage);
        if (string.IsNullOrWhiteSpace(name)) return Result<int>.Fail(ResultCode.Invalid, "Err_NameRequired");
        using var db = factory.Create();
        var entity = new ProductUnitName { Name = name.Trim() };
        db.ProductUnitNames.Add(entity);
        return Persist.WithId(await Persist.Save(db), entity.Id);
    }
}

public sealed class ExchangeRateDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<ExchangeRate>> List()
    {
        using var db = factory.Create();
        return await db.ExchangeRates.AsNoTracking().OrderByDescending(x => x.Date).ToListAsync();
    }

    /// <summary>The rate in effect on a date: that day's rate, else the latest earlier one.</summary>
    [Exempt("read-only lookup")]
    public async Task<decimal?> RateOn(DateOnly date)
    {
        using var db = factory.Create();
        return await db.ExchangeRates.Where(x => x.Date <= date).OrderByDescending(x => x.Date)
            .Select(x => (decimal?)x.UsdToIqd).FirstOrDefaultAsync();
    }

    [Requires(Permissions.SettingsManage)]
    public async Task<Result<int>> Save(ExchangeRate input)
    {
        ctx.Require(Permissions.SettingsManage);
        if (input is null || input.UsdToIqd <= 0) return Result<int>.Fail(ResultCode.Invalid, "Err_RatePositive");
        using var db = factory.Create();
        var e = input.Id == 0 ? db.ExchangeRates.Add(new ExchangeRate()).Entity : await db.ExchangeRates.FindAsync(input.Id);
        if (e is null) return Result<int>.Fail(ResultCode.NotFound);
        e.Date = input.Date;
        e.UsdToIqd = input.UsdToIqd;
        return Persist.WithId(await Persist.Save(db, "Err_RateDateExists"), e.Id);
    }

    [Requires(Permissions.SettingsManage)]
    public async Task<Result> Delete(int id)
    {
        ctx.Require(Permissions.SettingsManage);
        using var db = factory.Create();
        var e = await db.ExchangeRates.FindAsync(id);
        if (e is null) return Result.Fail(ResultCode.NotFound);
        db.ExchangeRates.Remove(e);
        return await Persist.Save(db);
    }
}
