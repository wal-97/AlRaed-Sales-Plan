using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

public class SeedTests : DbTest
{
    [Fact]
    public async Task Seed_is_complete_after_migrate_and_a_second_migrate_changes_nothing()
    {
        async Task<(int accounts, int warehouses, int sequences, int roles, int grants)> Counts()
        {
            await using var db = Factory.Create();
            return (await db.Accounts.CountAsync(a => a.IsSystem), await db.Warehouses.CountAsync(),
                await db.Sequences.CountAsync(), await db.Roles.CountAsync(), await db.RolePermissions.CountAsync());
        }

        var first = await Counts();
        Assert.Equal(9, first.accounts); // + currency position (Posting migration)
        Assert.Equal(2, first.warehouses);
        Assert.Equal(Enum.GetValues<DocumentType>().Length, first.sequences);
        Assert.Equal(4, first.roles);
        Assert.Equal(RoleCodes.DefaultGrants.Sum(g => g.Value.Length), first.grants);

        await using (var db = Factory.Create()) await db.Database.MigrateAsync();
        Assert.Equal(first, await Counts());

        await using var check = Factory.Create();
        // The frozen literals in the migration must equal the documented default grants key for key.
        var seeded = await check.RolePermissions.Join(check.Roles, p => p.RoleId, r => r.Id, (p, r) => r.SystemCode + ":" + p.PermissionKey).ToListAsync();
        var expected = RoleCodes.DefaultGrants.SelectMany(g => g.Value.Select(k => g.Key + ":" + k));
        Assert.Equal(expected.Order(), seeded.Order());
        Assert.True(await check.Warehouses.AnyAsync(w => w.SystemCode == SystemWarehouses.Main && w.Kind == WarehouseKind.Sellable && w.IsDefault));
        Assert.True(await check.Warehouses.AnyAsync(w => w.SystemCode == SystemWarehouses.Damaged && w.Kind == WarehouseKind.Damaged));
        foreach (var code in new[] { SystemAccounts.Inventory, SystemAccounts.Sales, SystemAccounts.CostOfSales, SystemAccounts.DamageLoss,
                     SystemAccounts.StockVariance, SystemAccounts.InstallmentDiscount, SystemAccounts.OpeningBalances, SystemAccounts.CashCustomer })
            Assert.True(await check.Accounts.AnyAsync(a => a.SystemCode == code), code);
        Assert.False(await check.Users.AnyAsync()); // no account in the migrations: the default one is made at first run
    }
}

public class FirstAdminTests : DbTest
{
    [Fact]
    public async Task First_admin_is_created_once_then_rejected()
    {
        var users = Svc<UserDataServices>();
        Assert.False(await users.AnyUsers());
        Assert.True((await users.CreateFirstAdmin("Admin", "admin", "Passw0rd!")).IsOk);
        Assert.True(await users.AnyUsers());

        var second = await users.CreateFirstAdmin("Other", "other", "Passw0rd!");
        Assert.Equal(ResultCode.Rejected, second.Code);
        await using var db = Factory.Create();
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Concurrent_first_admin_requests_create_exactly_one_user()
    {
        var users = Svc<UserDataServices>();
        var results = await Task.WhenAll(
            Task.Run(() => users.CreateFirstAdmin("A", "a-admin", "Passw0rd!")),
            Task.Run(() => users.CreateFirstAdmin("B", "b-admin", "Passw0rd!")),
            Task.Run(() => users.CreateFirstAdmin("C", "c-admin", "Passw0rd!")));

        Assert.Equal(1, results.Count(r => r.IsOk));
        Assert.All(results.Where(r => !r.IsOk), r => Assert.Equal(ResultCode.Rejected, r.Code));
        await using var db = Factory.Create();
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Empty_password_is_rejected_by_the_service()
    {
        var r = await Svc<UserDataServices>().CreateFirstAdmin("Admin", "admin", "");
        Assert.Equal(ResultCode.Invalid, r.Code);
        Assert.Equal("Err_PasswordTooShort", r.Detail);
    }

    [Fact]
    public async Task Default_admin_is_created_once_and_signs_in_with_1_and_1()
    {
        var users = Svc<UserDataServices>();
        await users.EnsureDefaultAdmin("Admin");
        await users.EnsureDefaultAdmin("Admin"); // a second start adds nothing
        await using (var db = Factory.Create())
            Assert.Equal(1, await db.Users.CountAsync());

        Assert.True((await users.SignIn("1", "1")).IsOk);
        Assert.True(Ctx.IsAdmin);
    }

    [Fact]
    public async Task Default_admin_is_not_added_when_users_exist()
    {
        var users = Svc<UserDataServices>();
        Assert.True((await users.CreateFirstAdmin("Owner", "owner", "x")).IsOk); // one-letter passwords are accepted
        await users.EnsureDefaultAdmin("Admin");
        Assert.False((await users.SignIn("1", "1")).IsOk);
        await using var db = Factory.Create();
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Password_is_stored_only_as_hash_and_salt()
    {
        await Svc<UserDataServices>().CreateFirstAdmin("Admin", "admin", "Passw0rd!");
        await using var db = Factory.Create();
        var u = await db.Users.SingleAsync();
        Assert.Equal(32, u.PasswordHash.Length);
        Assert.Equal(16, u.PasswordSalt.Length);
        Assert.DoesNotContain("Passw0rd!", System.Text.Encoding.Unicode.GetString(u.PasswordHash));
        Assert.True(PasswordHasher.Verify("Passw0rd!", u.PasswordHash, u.PasswordSalt, u.PasswordIterations));
    }
}

public class SignInTests : DbTest
{
    [Fact]
    public async Task Sign_in_succeeds_and_failures_look_identical()
    {
        await SignInAsAdmin();
        var users = Svc<UserDataServices>();
        await using (var db = Factory.Create())
        {
            var cashier = await db.Roles.SingleAsync(r => r.SystemCode == RoleCodes.Cashier);
            Assert.True((await users.Save(new UserEdit(0, "Off", "off", cashier.Id, false, "Passw0rd!"))).IsOk);
        }

        var wrongPassword = await users.SignIn("admin", "wrong-pass");
        var unknownUser = await users.SignIn("nobody", "Passw0rd!");
        var inactiveUser = await users.SignIn("off", "Passw0rd!");
        Assert.Equal(wrongPassword, unknownUser);
        Assert.Equal(wrongPassword, inactiveUser);
        Assert.Equal("Err_SignInFailed", wrongPassword.Detail);

        Assert.True((await users.SignIn("admin", "Passw0rd!")).IsOk);
        Assert.True(Ctx.IsAdmin);
    }

    [Fact]
    public async Task Last_active_admin_cannot_be_deactivated_or_demoted_and_no_one_deactivates_self()
    {
        await SignInAsAdmin();
        var users = Svc<UserDataServices>();
        await using var db = Factory.Create();
        var admin = await db.Users.SingleAsync();
        var adminRole = await db.Roles.SingleAsync(r => r.SystemCode == RoleCodes.Admin);
        var cashierRole = await db.Roles.SingleAsync(r => r.SystemCode == RoleCodes.Cashier);

        // A second admin performs the edits, so the self-deactivation rule does not mask the last-admin rule.
        Assert.True((await users.Save(new UserEdit(0, "Boss2", "boss2", adminRole.Id, true, "Passw0rd!"))).IsOk);
        Assert.True((await users.SignIn("boss2", "Passw0rd!")).IsOk);
        Assert.Equal("Err_CannotDeactivateSelf", (await users.Save(new UserEdit(Ctx.UserId, "Boss2", "boss2", adminRole.Id, false, null))).Detail);

        // Demote the first admin: allowed while boss2 remains.
        Assert.True((await users.Save(new UserEdit(admin.Id, "Admin", "admin", cashierRole.Id, true, null))).IsOk);
        // boss2 is now the last active admin: demoting it must be refused.
        var demoteLast = await users.Save(new UserEdit(Ctx.UserId, "Boss2", "boss2", cashierRole.Id, true, null));
        Assert.Equal("Err_LastAdmin", demoteLast.Detail);
    }

    [Fact]
    public void User_listing_does_not_expose_hash_or_salt()
    {
        var props = typeof(UserRow).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(props, p => p.Contains("Hash") || p.Contains("Salt") || p.Contains("Password"));
    }
}
