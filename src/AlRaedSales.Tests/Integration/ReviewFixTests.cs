using AlRaedSales.Tests.Infrastructure;
using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Integration;

/// <summary>Regression tests for the adversarial review of day 1.</summary>
public class ReviewFixTests : DbTest
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SignInAsAdmin();
    }

    private static Product TwoUnits(string pieceCode, string cartonCode) => new()
    {
        Name = "Tea",
        Units =
        [
            new ProductUnit { Name = "piece", Factor = 1, IsBase = true, Barcode = pieceCode },
            new ProductUnit { Name = "carton", Factor = 12, Barcode = cartonCode },
        ],
    };

    [Fact]
    public async Task Two_barcodes_can_be_swapped_in_one_save()
    {
        var svc = Svc<ProductDataServices>();
        var id = (await svc.Save(TwoUnits("611", "612"))).Value;
        var card = (await svc.Get(id))!;
        card.Units.Single(u => u.Name == "piece").Barcode = "612";
        card.Units.Single(u => u.Name == "carton").Barcode = "611";
        var r = await svc.Save(card);
        Assert.True(r.IsOk, r.ToString());
        Assert.Equal("piece", (await svc.FindByBarcode("612"))!.UnitName);
        Assert.Equal("carton", (await svc.FindByBarcode("611"))!.UnitName);
    }

    [Fact]
    public async Task Barcode_of_a_deactivated_packaging_can_move_to_another_in_one_save()
    {
        var svc = Svc<ProductDataServices>();
        var id = (await svc.Save(TwoUnits("611", "612"))).Value;
        var card = (await svc.Get(id))!;
        var carton = card.Units.Single(u => u.Name == "carton");
        carton.IsActive = false;
        card.Units.Single(u => u.Name == "piece").Barcode = carton.Barcode;
        Assert.True((await svc.Save(card)).IsOk);
        Assert.Equal("piece", (await svc.FindByBarcode("612"))!.UnitName);
    }

    [Fact]
    public async Task Too_long_values_are_rejected_as_invalid_not_as_an_unexpected_error()
    {
        var r = await Svc<GroupDataServices>().Save(new ProductGroup { Name = "Drinks", Color = "#1234567890" });
        Assert.Equal(ResultCode.Invalid, r.Code);
        Assert.Equal("Err_TooLong", r.Detail);

        var p = TwoUnits(new string('1', 65), "612");
        Assert.Equal("Err_TooLong", (await Svc<ProductDataServices>().Save(p)).Detail);
    }

    [Fact]
    public async Task A_user_manager_who_is_not_admin_cannot_escalate()
    {
        // An accountant role extended with Users.Manage.
        var roles = Svc<RoleDataServices>();
        var accountant = (await roles.List()).Single(r => r.SystemCode == RoleCodes.Accountant);
        Assert.True((await roles.Save(accountant.Id, accountant.Name, [.. accountant.Permissions, Permissions.UsersManage])).IsOk);

        var users = Svc<UserDataServices>();
        Assert.True((await users.Save(new UserEdit(0, "Acc", "acc", accountant.Id, true, "Passw0rd!"))).IsOk);
        Assert.True((await users.SignIn("acc", "Passw0rd!")).IsOk);
        Assert.False(Ctx.IsAdmin);

        await using var db = Factory.Create();
        var adminRole = await db.Roles.SingleAsync(r => r.SystemCode == RoleCodes.Admin);
        var admin = await db.Users.SingleAsync(u => u.LogName == "admin");

        // cannot make themselves (or anyone) admin
        Assert.Equal("Err_AdminOnly", (await users.Save(new UserEdit(Ctx.UserId, "Acc", "acc", adminRole.Id, true, null))).Detail);
        Assert.Equal("Err_AdminOnly", (await users.Save(new UserEdit(0, "X", "x", adminRole.Id, true, "Passw0rd!"))).Detail);
        // cannot reset the administrator's password
        Assert.Equal("Err_AdminOnly", (await users.Save(new UserEdit(admin.Id, admin.Name, admin.LogName, adminRole.Id, true, "Hacked123!"))).Detail);
        // cannot widen their own role
        Assert.Equal("Err_AdminOnly", (await roles.Save(accountant.Id, accountant.Name, Permissions.All.ToList())).Detail);
    }

    [Fact]
    public async Task A_user_manager_cannot_hand_out_permissions_they_do_not_hold()
    {
        var roles = Svc<RoleDataServices>();
        var users = Svc<UserDataServices>();
        // A role holding only Users.Manage with a user in it, and an accountant account.
        var managerRole = (await roles.Save(0, "Manager", [Permissions.UsersManage])).Value;
        Assert.True((await users.Save(new UserEdit(0, "Mgr", "mgr", managerRole, true, "Passw0rd!"))).IsOk);
        var accountant = (await roles.List()).Single(r => r.SystemCode == RoleCodes.Accountant);
        var accId = (await users.Save(new UserEdit(0, "Acc", "acc2", accountant.Id, true, "Passw0rd!"))).Value;

        Assert.True((await users.SignIn("mgr", "Passw0rd!")).IsOk);
        Assert.False(Ctx.IsAdmin);

        // cannot create a role with permissions they lack, nor add such permissions to another role
        Assert.Equal("Err_AdminOnly", (await roles.Save(0, "Super", Permissions.All.ToList())).Detail);
        Assert.Equal("Err_AdminOnly", (await roles.Save(accountant.Id, accountant.Name, [.. accountant.Permissions, Permissions.SettingsManage])).Detail);
        // cannot put anyone into a role that holds more than they do, nor take over such an account
        Assert.Equal("Err_AdminOnly", (await users.Save(new UserEdit(0, "X", "x", accountant.Id, true, "Passw0rd!"))).Detail);
        Assert.Equal("Err_AdminOnly", (await users.Save(new UserEdit(accId, "Acc", "acc2", accountant.Id, true, "Hacked123!"))).Detail);
        // but still manages within their own permissions
        var clerk = await roles.Save(0, "Clerk", [Permissions.UsersManage]);
        Assert.True(clerk.IsOk, clerk.ToString());
        Assert.True((await users.Save(new UserEdit(0, "Y", "y", clerk.Value, true, "Passw0rd!"))).IsOk);
    }

    [Fact]
    public async Task Concurrent_default_warehouse_changes_never_surface_as_unexpected_errors()
    {
        var wh = Svc<WarehouseDataServices>();
        var a = (await wh.Save(new Warehouse { Name = "A", Kind = WarehouseKind.Sellable })).Value;
        var b = (await wh.Save(new Warehouse { Name = "B", Kind = WarehouseKind.Sellable })).Value;
        for (var i = 0; i < 5; i++)
        {
            var results = await Task.WhenAll(
                Task.Run(() => wh.Save(new Warehouse { Id = a, Name = "A", Kind = WarehouseKind.Sellable, IsDefault = true })),
                Task.Run(() => wh.Save(new Warehouse { Id = b, Name = "B", Kind = WarehouseKind.Sellable, IsDefault = true })));
            Assert.All(results, r => Assert.True(r.IsOk || r.Code == ResultCode.Conflict || r.Detail == "Err_ChooseAnotherDefault", r.ToString()));
            Assert.Single(await wh.List(), w => w.IsDefault);
        }
    }
}

public class NumberInputTests
{
    [Theory]
    [InlineData("1.5", true, 1.5)]
    [InlineData("-2", true, -2)]
    [InlineData(" 12 ", true, 12)]
    [InlineData("1,5", false, 0)]
    [InlineData("1,500", true, 1500)]
    [InlineData("1,234,567.25", true, 1234567.25)]
    [InlineData("-30,000", true, -30000)]
    [InlineData("15,00", false, 0)]
    [InlineData("1,5000", false, 0)]
    [InlineData(",500", false, 0)]
    [InlineData("abc", false, 0)]
    public void Input_numbers_use_dot_decimal_and_reject_commas(string text, bool ok, double expected)
    {
        Assert.Equal(ok, AppCulture.TryParseInput(text, out var v));
        if (ok) Assert.Equal((decimal)expected, v);
    }

    [Theory]
    [InlineData(30000, "30,000")]
    [InlineData(1234.5678, "1,234.5678")]
    [InlineData(0.25, "0.25")]
    public void Input_format_groups_thousands_and_round_trips(double raw, string shown)
    {
        var value = (decimal)raw;
        Assert.Equal(shown, AppCulture.FormatInput(value));
        Assert.True(AppCulture.TryParseInput(AppCulture.FormatInput(value), out var back));
        Assert.Equal(value, back);
    }
}
