using System.Data;
using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.UserFolder;

public sealed record RoleRow(int Id, string Name, string? SystemCode, IReadOnlyList<string> Permissions)
{
    public bool IsAdmin => SystemCode == RoleCodes.Admin;
    public bool IsSystem => SystemCode is not null;
}

public sealed class RoleDataServices(AppDbContextFactory factory, UserContext ctx, UserDataServices users)
{
    [Requires(Permissions.UsersManage)]
    public async Task<List<RoleRow>> List()
    {
        ctx.Require(Permissions.UsersManage);
        using var db = factory.Create();
        var roles = await db.Roles.Include(r => r.Permissions).OrderBy(r => r.Id).ToListAsync();
        return roles.Select(r => new RoleRow(r.Id, r.Name, r.SystemCode,
            r.SystemCode == RoleCodes.Admin ? Permissions.All.ToList() : r.Permissions.Select(p => p.PermissionKey).ToList())).ToList();
    }

    /// <summary>Creates or updates a role and replaces its permission set. The admin role's permissions are fixed.</summary>
    [Requires(Permissions.UsersManage)]
    public async Task<Result<int>> Save(int id, string name, IReadOnlyCollection<string> permissions)
    {
        ctx.Require(Permissions.UsersManage);
        if (string.IsNullOrWhiteSpace(name)) return Result<int>.Fail(ResultCode.Invalid, "Err_NameRequired");
        permissions ??= [];
        if (permissions.Any(p => !Permissions.All.Contains(p))) return Result<int>.Fail(ResultCode.Invalid);

        try
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            Role role;
            if (id == 0)
            {
                role = new Role();
                db.Roles.Add(role);
            }
            else
            {
                var found = await db.Roles.Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == id);
                if (found is null) return Result<int>.Fail(ResultCode.NotFound);
                role = found;
            }

            // Only an administrator may change the permissions of the role they belong to; otherwise a user
            // holding Users.Manage could grant themselves everything.
            var changesOwnPermissions = role.Id != 0 && role.Id == ctx.RoleId &&
                !role.Permissions.Select(p => p.PermissionKey).ToHashSet().SetEquals(permissions);
            if (changesOwnPermissions && !ctx.IsAdmin) return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");
            // No one grants what they do not hold: a non-administrator may add to any role (new or existing)
            // only permissions they have themselves; otherwise a new all-permission role would be the way around.
            var held = role.Permissions.Select(p => p.PermissionKey).ToHashSet();
            if (!ctx.IsAdmin && permissions.Any(k => !held.Contains(k) && !ctx.Has(k)))
                return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");

            role.Name = name.Trim();
            if (role.SystemCode != RoleCodes.Admin)
            {
                // Explicit deletes: every FK is Restrict, so orphans are never removed implicitly.
                db.RolePermissions.RemoveRange(role.Permissions.Where(p => !permissions.Contains(p.PermissionKey)).ToList());
                foreach (var key in permissions.Distinct().Where(k => role.Permissions.All(p => p.PermissionKey != k)))
                    role.Permissions.Add(new RolePermission { PermissionKey = key });
            }

            await db.SaveChangesAsync();
            await tx.CommitAsync();
            if (role.Id == ctx.RoleId) await users.RefreshCurrent();
            return Result<int>.Ok(role.Id);
        }
        catch (Exception ex) when (SqlErrors.IsUnique(ex))
        {
            return Result<int>.Fail(ResultCode.Duplicate, "Err_NameExists");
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

    [Requires(Permissions.UsersManage)]
    public async Task<Result> Delete(int id)
    {
        ctx.Require(Permissions.UsersManage);
        using var db = factory.Create();
        var role = await db.Roles.Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == id);
        if (role is null) return Result.Fail(ResultCode.NotFound);
        if (role.SystemCode is not null) return Result.Fail(ResultCode.Rejected, "Err_SystemRecord");
        db.RolePermissions.RemoveRange(role.Permissions);
        db.Roles.Remove(role);
        try
        {
            await db.SaveChangesAsync();
            return Result.Ok();
        }
        catch (DbUpdateException ex) when (SqlErrors.IsInUse(ex))
        {
            return Result.Fail(ResultCode.InUse, "Err_InUse");
        }
    }
}
