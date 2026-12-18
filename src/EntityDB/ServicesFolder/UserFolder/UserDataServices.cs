using System.Data;
using Domain;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.UserFolder;

public sealed record UserRow(int Id, string Name, string LogName, int RoleId, string RoleName, bool IsActive, int? CashBoxId = null);

public sealed record UserEdit(int Id, string Name, string LogName, int RoleId, bool IsActive, string? NewPassword, int? CashBoxId = null);

public sealed class UserDataServices(AppDbContextFactory factory, UserContext ctx)
{
    [Exempt("first-run check before anyone can sign in")]
    public async Task<bool> AnyUsers()
    {
        using var db = factory.Create();
        return await db.Users.AnyAsync();
    }

    /// <summary>The default administrator account created on first run (the owner's choice: docs/01 §7).</summary>
    public const string DefaultLogName = "1";
    public const string DefaultPassword = "1";

    /// <summary>First run: creates the default administrator (1 / 1) when no user exists; otherwise does nothing.</summary>
    [Exempt("first-run setup before anyone can sign in; does nothing once any user exists")]
    public async Task EnsureDefaultAdmin(string name)
    {
        if (await AnyUsers()) return;
        var r = await CreateFirstAdmin(name, DefaultLogName, DefaultPassword);
        // Rejected = another machine created the first user meanwhile, which is the same outcome.
        if (!r.IsOk && r.Code != ResultCode.Rejected) throw new InvalidOperationException(r.ToString());
    }

    /// <summary>Creates the first administrator. Rejected once any user exists, even under concurrent calls.</summary>
    [Exempt("first-run setup; guarded by 'no users exist' inside a serializable transaction")]
    public async Task<Result> CreateFirstAdmin(string name, string logName, string password)
    {
        var invalid = ValidateIdentity(name, logName) ?? ValidatePassword(password);
        if (invalid is not null) return invalid;

        var (hash, salt, iterations) = PasswordHasher.Hash(password);
        try
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            if (await db.Users.AnyAsync()) return Result.Fail(ResultCode.Rejected, "Err_AdminExists");

            var adminRole = await db.Roles.SingleOrDefaultAsync(r => r.SystemCode == RoleCodes.Admin);
            if (adminRole is null) return Result.Fail(ResultCode.Failed, "Err_AdminRoleMissing");

            var user = new User
            {
                Name = name.Trim(), LogName = logName.Trim(), RoleId = adminRole.Id, IsActive = true,
                PasswordHash = hash, PasswordSalt = salt, PasswordIterations = iterations,
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            await AddDefaultQuickAccess(db, user.Id);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Result.Ok();
        }
        catch (Exception ex) when (SqlErrors.IsDeadlock(ex) || SqlErrors.IsUnique(ex))
        {
            return Result.Fail(ResultCode.Rejected, "Err_AdminExists");
        }
        catch (Exception ex) when (SqlErrors.IsTruncation(ex))
        {
            return Result.Fail(ResultCode.Invalid, "Err_TooLong");
        }
    }

    /// <summary>Verifies credentials and signs the user into <see cref="UserContext"/>.
    /// Unknown user, wrong password and inactive user all return the same result.</summary>
    [Exempt("sign-in")]
    public async Task<Result> SignIn(string logName, string password)
    {
        using var db = factory.Create();
        var user = await db.Users.Include(u => u.Role).ThenInclude(r => r!.Permissions)
            .SingleOrDefaultAsync(u => u.LogName == (logName ?? "").Trim());

        if (user is null)
        {
            PasswordHasher.DummyVerify(password);
            return Result.Fail(ResultCode.Rejected, "Err_SignInFailed");
        }
        var ok = PasswordHasher.Verify(password ?? "", user.PasswordHash, user.PasswordSalt, user.PasswordIterations);
        if (!ok || !user.IsActive) return Result.Fail(ResultCode.Rejected, "Err_SignInFailed");

        Apply(user);
        return Result.Ok();
    }

    /// <summary>
    /// The signed-in user changes their own password: the current one must match, and the new one follows the same rule
    /// as on the users screen. A wrong current password is refused without telling which part failed.
    /// </summary>
    [Exempt("any signed-in user changes only their own password, after proving the current one")]
    public async Task<Result> ChangeOwnPassword(string currentPassword, string newPassword)
    {
        if (!ctx.IsSignedIn) return Result.Fail(ResultCode.Rejected, "Err_SignInFailed");
        if (ValidatePassword(newPassword) is { } invalid) return invalid;
        using var db = factory.Create();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == ctx.UserId);
        if (user is null || !PasswordHasher.Verify(currentPassword ?? "", user.PasswordHash, user.PasswordSalt, user.PasswordIterations))
            return Result.Fail(ResultCode.Rejected, "Err_CurrentPasswordWrong");
        var (hash, salt, iterations) = PasswordHasher.Hash(newPassword);
        user.PasswordHash = hash;
        user.PasswordSalt = salt;
        user.PasswordIterations = iterations;
        return await Persist.Save(db);
    }

    /// <summary>Reloads the signed-in user's role and permissions (after editing roles or users).</summary>
    [Exempt("refreshes the caller's own session only")]
    public async Task RefreshCurrent()
    {
        if (!ctx.IsSignedIn) return;
        using var db = factory.Create();
        var user = await db.Users.Include(u => u.Role).ThenInclude(r => r!.Permissions)
            .SingleOrDefaultAsync(u => u.Id == ctx.UserId);
        if (user is null || !user.IsActive) { ctx.SignOut(); return; }
        Apply(user);
    }

    private void Apply(User user)
    {
        ctx.CashBoxId = user.CashBoxId;
        ctx.SignIn(user.Id, user.Name, user.RoleId, user.Role?.SystemCode,
            user.Role?.Permissions.Select(p => p.PermissionKey) ?? []);
    }

    [Requires(Permissions.UsersManage)]
    public async Task<List<UserRow>> List()
    {
        ctx.Require(Permissions.UsersManage);
        using var db = factory.Create();
        return await db.Users.OrderBy(u => u.Name)
            .Select(u => new UserRow(u.Id, u.Name, u.LogName, u.RoleId, u.Role!.Name, u.IsActive, u.CashBoxId))
            .ToListAsync();
    }

    [Requires(Permissions.UsersManage)]
    public async Task<Result<int>> Save(UserEdit edit)
    {
        ctx.Require(Permissions.UsersManage);
        if (edit is null) return Result<int>.Fail(ResultCode.Invalid);
        var invalid = ValidateIdentity(edit.Name, edit.LogName);
        if (invalid is null && (edit.Id == 0 || !string.IsNullOrEmpty(edit.NewPassword)))
            invalid = ValidatePassword(edit.NewPassword);
        if (invalid is not null) return Result<int>.From(invalid);

        try
        {
            using var db = factory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            var role = await db.Roles.Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == edit.RoleId);
            if (role is null) return Result<int>.Fail(ResultCode.Invalid, "Err_RoleRequired");
            var currentBox = edit.Id == 0 ? null : await db.Users.Where(u => u.Id == edit.Id).Select(u => u.CashBoxId).SingleOrDefaultAsync();
            // A new binding must be to an active cash box; keeping an existing one (even if since deactivated) is allowed.
            if (edit.CashBoxId is not null && edit.CashBoxId != currentBox
                && !await db.Accounts.AnyAsync(a => a.Id == edit.CashBoxId && a.Kind == AccountKind.CashBox && a.IsActive))
                return Result<int>.Fail(ResultCode.Invalid, "Err_CashBoxRequired");
            // Nobody but an administrator changes their own cash-box binding (it is a restriction, not a preference).
            if (edit.Id == ctx.UserId && edit.CashBoxId != currentBox && !ctx.IsAdmin)
                return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");
            // Nor does a bound non-administrator hand out a looser binding (an unbound account they could sign in with):
            // they bind others to their own box, or keep what is already there.
            if (!ctx.IsAdmin && ctx.CashBoxId is { } own && edit.CashBoxId != own && (edit.Id == 0 || edit.CashBoxId != currentBox))
                return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");
            // Granting the admin role is reserved to administrators (no self-escalation through Users.Manage).
            if (role.SystemCode == RoleCodes.Admin && !ctx.IsAdmin) return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");
            // No one hands out what they do not hold: a non-administrator assigns only roles within their own
            // permissions (otherwise they could create an account in a stronger role and sign in with it).
            if (!ctx.IsAdmin && role.Permissions.Any(p => !ctx.Has(p.PermissionKey)))
                return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");

            User user;
            if (edit.Id == 0)
            {
                user = new User();
                db.Users.Add(user);
            }
            else
            {
                var found = await db.Users.Include(u => u.Role).ThenInclude(r => r!.Permissions).SingleOrDefaultAsync(u => u.Id == edit.Id);
                if (found is null) return Result<int>.Fail(ResultCode.NotFound);
                user = found;
                // An administrator's account (role, name, password, state) is edited by administrators only.
                if (user.Role?.SystemCode == RoleCodes.Admin && !ctx.IsAdmin)
                    return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");
                // Nor may a non-administrator edit (or reset the password of) an account that holds more than they do.
                if (!ctx.IsAdmin && user.Role is not null && user.Role.Permissions.Any(p => !ctx.Has(p.PermissionKey)))
                    return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");
                // Changing one's own role is not self-service either.
                if (edit.Id == ctx.UserId && role.Id != user.RoleId && !ctx.IsAdmin)
                    return Result<int>.Fail(ResultCode.Rejected, "Err_AdminOnly");
                if (edit.Id == ctx.UserId && !edit.IsActive)
                    return Result<int>.Fail(ResultCode.Rejected, "Err_CannotDeactivateSelf");

                var losesAdmin = user.Role?.SystemCode == RoleCodes.Admin && user.IsActive
                                 && (!edit.IsActive || role.SystemCode != RoleCodes.Admin);
                if (losesAdmin && !await OtherActiveAdminExists(db, user.Id))
                    return Result<int>.Fail(ResultCode.Rejected, "Err_LastAdmin");
            }

            user.Name = edit.Name.Trim();
            user.LogName = edit.LogName.Trim();
            user.RoleId = role.Id;
            user.IsActive = edit.IsActive;
            user.CashBoxId = edit.CashBoxId; // a cashier's own cash box (docs/01 §4)
            if (!string.IsNullOrEmpty(edit.NewPassword))
            {
                var (hash, salt, it) = PasswordHasher.Hash(edit.NewPassword);
                user.PasswordHash = hash; user.PasswordSalt = salt; user.PasswordIterations = it;
            }

            await db.SaveChangesAsync();
            if (edit.Id == 0)
            {
                await AddDefaultQuickAccess(db, user.Id);
                await db.SaveChangesAsync();
            }
            await tx.CommitAsync();
            if (user.Id == ctx.UserId) await RefreshCurrent();
            return Result<int>.Ok(user.Id);
        }
        catch (Exception ex) when (SqlErrors.IsUnique(ex))
        {
            return Result<int>.Fail(ResultCode.Duplicate, "Err_LogNameExists");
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

    private static Task<bool> OtherActiveAdminExists(AppDbContext db, int exceptUserId) =>
        db.Users.AnyAsync(u => u.Id != exceptUserId && u.IsActive && u.Role!.SystemCode == RoleCodes.Admin);

    private static async Task AddDefaultQuickAccess(AppDbContext db, int userId)
    {
        var items = await db.QuickAccessItems.Where(x => QuickAccessDefaults.FormKeys.Contains(x.FormKey))
            .OrderBy(x => x.SortOrder).ToListAsync();
        if (items.Count != QuickAccessDefaults.FormKeys.Length)
            throw new InvalidOperationException("The quick-access defaults are missing from the catalog.");
        db.UserQuickAccess.AddRange(items.Select((x, i) => new UserQuickAccess
        {
            UserId = userId,
            ItemId = x.Id,
            SortOrder = i,
        }));
    }

    private static Result? ValidateIdentity(string? name, string? logName)
    {
        if (string.IsNullOrWhiteSpace(name)) return Result.Fail(ResultCode.Invalid, "Err_NameRequired");
        if (string.IsNullOrWhiteSpace(logName)) return Result.Fail(ResultCode.Invalid, "Err_LogNameRequired");
        return null;
    }

    private static Result? ValidatePassword(string? password) =>
        password is null || password.Length < PasswordHasher.MinLength
            ? Result.Fail(ResultCode.Invalid, "Err_PasswordTooShort")
            : null;
}
