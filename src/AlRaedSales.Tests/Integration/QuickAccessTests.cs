using Domain.Models;
using Domain.Security;
using EntityDB.ServicesFolder.UserFolder;
using AlRaedSales.Tests.Infrastructure;

namespace AlRaedSales.Tests.Integration;

public sealed class QuickAccessTests : DbTest
{
    [Fact]
    public async Task Preferences_are_per_user_and_bulk_changes_validate_before_saving()
    {
        await SignInAsAdmin();
        var quickAccess = Svc<QuickAccessDataServices>();
        var adminDefaults = await quickAccess.Choices();
        Assert.Equal(QuickAccessDefaults.FormKeys.Order(), adminDefaults.Where(x => x.IsSelected).Select(x => x.FormKey).Order());

        var invalid = await quickAccess.SetSelections(["products", "missing-screen"], false);
        Assert.False(invalid.IsOk);
        Assert.Equal(QuickAccessDefaults.FormKeys.Order(), (await quickAccess.Choices())
            .Where(x => x.IsSelected).Select(x => x.FormKey).Order());

        Assert.True((await quickAccess.SetSelections(["sale", "purchase"], true)).IsOk);
        var adminSelected = (await quickAccess.Choices()).Where(x => x.IsSelected).Select(x => x.FormKey).ToHashSet();
        Assert.Contains("sale", adminSelected);
        Assert.Contains("purchase", adminSelected);

        await SignInAs(RoleCodes.Cashier, "cashier");
        var cashierChoices = await quickAccess.Choices();
        Assert.DoesNotContain(cashierChoices, x => x.FormKey == "purchase");
        Assert.DoesNotContain(cashierChoices, x => x.FormKey == "purchase" && x.IsSelected);
        var denied = await quickAccess.SetSelection("purchase", true);
        Assert.False(denied.IsOk);

        Assert.True((await Svc<UserDataServices>().SignIn("admin", "Passw0rd!")).IsOk);
        Assert.Equal(adminSelected, (await quickAccess.Choices()).Where(x => x.IsSelected).Select(x => x.FormKey).ToHashSet());
    }
}
