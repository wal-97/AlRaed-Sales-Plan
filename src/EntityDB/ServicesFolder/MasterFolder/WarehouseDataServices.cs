using System.Data;
using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.MasterFolder;

public sealed class WarehouseDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<Warehouse>> List(string? search = null, bool includeInactive = true, WarehouseKind? kind = null)
    {
        using var db = factory.Create();
        var q = db.Warehouses.AsNoTracking();
        if (!includeInactive) q = q.Where(x => x.IsActive);
        if (kind is not null) q = q.Where(x => x.Kind == kind);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => x.Name.Contains(search.Trim()));
        return await q.OrderByDescending(x => x.IsDefault).ThenBy(x => x.Name).ToListAsync();
    }

    /// <summary>Saves a warehouse. Making it default clears the previous default in the same transaction.
    /// The default warehouse and the last active damaged warehouse cannot be deactivated.</summary>
    [Requires(Permissions.WarehousesManage)]
    public async Task<Result<int>> Save(Warehouse input)
    {
        ctx.Require(Permissions.WarehousesManage);
        if (input is null || string.IsNullOrWhiteSpace(input.Name)) return Result<int>.Fail(ResultCode.Invalid, "Err_NameRequired");
        return await Persist.Guard(() => SaveCore(input));
    }

    private async Task<Result<int>> SaveCore(Warehouse input)
    {
        using var db = factory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var e = input.Id == 0 ? db.Warehouses.Add(new Warehouse()).Entity : await db.Warehouses.FindAsync(input.Id);
        if (e is null) return Result<int>.Fail(ResultCode.NotFound);

        if (e.SystemCode is not null && input.Kind != e.Kind)
            return Result<int>.Fail(ResultCode.Rejected, "Err_SystemRecord");
        if (input.IsDefault && (!input.IsActive || input.Kind != WarehouseKind.Sellable))
            return Result<int>.Fail(ResultCode.Invalid, "Err_DefaultMustBeActiveSellable");
        if (e.IsDefault && !input.IsDefault)
            return Result<int>.Fail(ResultCode.Rejected, "Err_ChooseAnotherDefault");
        if (e.Id != 0 && e.Kind == WarehouseKind.Damaged && e.IsActive && (!input.IsActive || input.Kind != WarehouseKind.Damaged)
            && !await db.Warehouses.AnyAsync(w => w.Id != e.Id && w.IsActive && w.Kind == WarehouseKind.Damaged))
            return Result<int>.Fail(ResultCode.Rejected, "Err_LastDamagedWarehouse");

        if (input.IsDefault && !e.IsDefault)
        {
            foreach (var other in await db.Warehouses.Where(w => w.IsDefault).ToListAsync()) other.IsDefault = false;
            await db.SaveChangesAsync(); // clear before set: the filtered unique index allows one default
        }

        e.Name = input.Name.Trim();
        e.Kind = input.Kind;
        e.IsActive = input.IsActive;
        e.IsDefault = input.IsDefault;
        var r = await Persist.Save(db);
        if (r.IsOk) await tx.CommitAsync();
        return Persist.WithId(r, e.Id);
    }

    [Requires(Permissions.WarehousesManage)]
    public async Task<Result> Delete(int id)
    {
        ctx.Require(Permissions.WarehousesManage);
        return await Persist.Guard(async () =>
        {
            using var db = factory.Create();
            // Serializable like Save, so a concurrent deactivation cannot leave no active damaged warehouse.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var e = await db.Warehouses.FindAsync(id);
            if (e is null) return Result.Fail(ResultCode.NotFound);
            if (e.SystemCode is not null || e.IsDefault) return Result.Fail(ResultCode.Rejected, "Err_SystemRecord");
            // Same rule as deactivation in Save: one active damaged warehouse must remain.
            if (e.Kind == WarehouseKind.Damaged && e.IsActive
                && !await db.Warehouses.AnyAsync(w => w.Id != e.Id && w.IsActive && w.Kind == WarehouseKind.Damaged))
                return Result.Fail(ResultCode.Rejected, "Err_LastDamagedWarehouse");
            db.Warehouses.Remove(e);
            var r = await Persist.Save(db);
            if (r.IsOk) await tx.CommitAsync();
            return r;
        });
    }
}

public sealed class AccountDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("read-only lookup")]
    public async Task<List<Account>> List(AccountKind? kind = null, string? search = null, bool includeInactive = true)
    {
        using var db = factory.Create();
        var q = db.Accounts.AsNoTracking();
        if (kind is not null) q = q.Where(x => x.Kind == kind);
        if (!includeInactive) q = q.Where(x => x.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(x => x.Name.Contains(s) || (x.Phone != null && x.Phone.Contains(s)));
        }
        return await q.OrderBy(x => x.Kind).ThenBy(x => x.Name).ToListAsync();
    }

    [Exempt("read-only lookup")]
    public async Task<Account?> GetBySystemCode(string code)
    {
        using var db = factory.Create();
        return await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.SystemCode == code);
    }

    /// <summary>System accounts can be renamed only: never deactivated, re-kinded, or deleted. Seeded ordinary accounts (the main cash box) keep their kind and are never deleted.</summary>
    /// <summary>
    /// The balance of every account of a kind, per currency, in one read (debit minus credit: what a customer owes is
    /// positive, what is owed to a supplier negative). Accounts without movements are absent.
    /// </summary>
    [Requires(Permissions.AccountsManage)]
    public async Task<Dictionary<int, Dictionary<Currency, decimal>>> Balances(AccountKind kind)
    {
        ctx.Require(Permissions.AccountsManage);
        using var db = factory.Create();
        var rows = await db.AccountBalances.AsNoTracking()
            .Where(b => db.Accounts.Any(a => a.Id == b.AccountId && a.Kind == kind))
            .ToListAsync();
        return rows.GroupBy(b => b.AccountId).ToDictionary(g => g.Key, g => g.ToDictionary(b => b.Currency, b => b.Balance));
    }

    [Requires(Permissions.AccountsManage)]
    public async Task<Result<int>> Save(Account input)
    {
        ctx.Require(Permissions.AccountsManage);
        if (input is null || string.IsNullOrWhiteSpace(input.Name)) return Result<int>.Fail(ResultCode.Invalid, "Err_NameRequired");
        if (!Enum.IsDefined(input.Kind) || (input.Id == 0 && input.Kind == AccountKind.System))
            return Result<int>.Fail(ResultCode.Invalid, "Err_AccountKindRequired");
        if (input.CreditLimit < 0) return Result<int>.Fail(ResultCode.Invalid, "Err_NegativeAmount");

        using var db = factory.Create();
        var e = input.Id == 0 ? db.Accounts.Add(new Account()).Entity : await db.Accounts.FindAsync(input.Id);
        if (e is null) return Result<int>.Fail(ResultCode.NotFound);
        if (e.IsSystem && (input.Kind != e.Kind || !input.IsActive))
            return Result<int>.Fail(ResultCode.Rejected, "Err_SystemRecord");
        if (e.SystemCode is not null && input.Kind != e.Kind)
            return Result<int>.Fail(ResultCode.Rejected, "Err_SystemRecord");
        if (!e.IsSystem && input.Kind == AccountKind.System)
            return Result<int>.Fail(ResultCode.Invalid, "Err_AccountKindRequired");

        e.Name = input.Name.Trim();
        e.Kind = input.Kind;
        e.Phone = Clean(input.Phone);
        e.Address = Clean(input.Address);
        e.Notes = Clean(input.Notes);
        e.DefaultPriceLevel = input.Kind == AccountKind.Customer ? input.DefaultPriceLevel : null;
        // Only customers have a limit; zero or empty means none.
        e.CreditLimit = input.Kind == AccountKind.Customer && input.CreditLimit > 0 ? input.CreditLimit : null;
        e.IsActive = input.IsActive;
        return Persist.WithId(await Persist.Save(db), e.Id);
    }

    [Requires(Permissions.AccountsManage)]
    public async Task<Result> Delete(int id)
    {
        ctx.Require(Permissions.AccountsManage);
        using var db = factory.Create();
        var e = await db.Accounts.FindAsync(id);
        if (e is null) return Result.Fail(ResultCode.NotFound);
        if (e.IsSystem || e.SystemCode is not null) return Result.Fail(ResultCode.Rejected, "Err_SystemRecord");
        db.Accounts.Remove(e);
        return await Persist.Save(db);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
