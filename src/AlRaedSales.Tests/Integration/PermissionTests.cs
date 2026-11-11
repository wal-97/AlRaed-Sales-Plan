using System.Reflection;
using AlRaedSales.Tests.Infrastructure;
using Domain.Security;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.EntityFrameworkCore;

namespace AlRaedSales.Tests.Integration;

public class PermissionTests : DbTest
{
    private static IEnumerable<Type> DataServiceTypes() =>
        typeof(UserDataServices).Assembly.GetTypes().Where(t => t.IsClass && t.IsPublic
            && t.Namespace?.StartsWith("EntityDB.ServicesFolder") == true && (t.Name.EndsWith("DataServices") || t.Name.EndsWith("Service")));

    private static IEnumerable<MethodInfo> PublicMethods(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName);

    /// <summary>Every public method of every data service declares its permission or an explicit exemption,
    /// so a method added on a later day cannot silently skip the check.</summary>
    [Fact]
    public void Every_data_service_method_is_mapped_to_a_permission_or_exempt()
    {
        var unmapped = DataServiceTypes().SelectMany(PublicMethods)
            .Where(m => m.GetCustomAttribute<RequiresAttribute>() is null && m.GetCustomAttribute<ExemptAttribute>() is null
                        && m.GetCustomAttribute<RequiresAnyAttribute>() is null)
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}").ToList();
        Assert.Empty(unmapped);
        Assert.All(DataServiceTypes().SelectMany(PublicMethods).Select(m => m.GetCustomAttribute<RequiresAttribute>()?.Permission)
            .Where(p => p is not null), p => Assert.Contains(p!, Permissions.All));
        Assert.Contains(DataServiceTypes(), t => t.Name == "DocumentService"); // the filter must see the posting services
    }

    /// <summary>Every document type maps to a permission (a new type without one fails here).</summary>
    [Fact]
    public void Every_document_type_has_a_permission()
    {
        foreach (var t in Enum.GetValues<Utility.DocumentType>()) Assert.Contains(DocumentPermissions.For(t), Permissions.All);
    }

    /// <summary>Calls every [Requires] method directly (no UI) as a signed-in user with no permissions:
    /// each must throw PermissionDeniedException before doing anything.</summary>
    [Fact]
    public async Task Every_guarded_method_rejects_a_user_without_the_permission()
    {
        Ctx.SignIn(999, "nobody", 999, null, []);
        var failures = new List<string>();
        foreach (var type in DataServiceTypes())
        {
            var svc = Services.GetService(type) ?? throw new InvalidOperationException($"{type.Name} not registered");
            foreach (var m in PublicMethods(type).Where(m => m.GetCustomAttribute<RequiresAttribute>() is not null
                                                             || m.GetCustomAttribute<RequiresAnyAttribute>() is not null))
            {
                var declaredAny = m.GetCustomAttribute<RequiresAnyAttribute>()?.Permissions;
                var declared = m.GetCustomAttribute<RequiresAttribute>()?.Permission ?? declaredAny![0];
                var args = m.GetParameters().Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
                try
                {
                    var result = m.Invoke(svc, args);
                    if (result is Task task) await task;
                    failures.Add($"{type.Name}.{m.Name}: no exception");
                }
                catch (Exception ex) when ((ex is TargetInvocationException tie ? tie.InnerException : ex) is PermissionDeniedException denied)
                {
                    // The method must check the permission it declares, not some other one.
                    var ok = declaredAny is not null ? declaredAny.Contains(denied.Permission) : denied.Permission == declared;
                    if (!ok) failures.Add($"{type.Name}.{m.Name}: checks {denied.Permission}, declares {declared}");
                }
                catch (Exception ex)
                {
                    failures.Add($"{type.Name}.{m.Name}: {(ex is TargetInvocationException t ? t.InnerException : ex)?.GetType().Name}");
                }
            }
        }
        Assert.Empty(failures);
    }

    [Fact]
    public async Task Storekeeper_does_not_see_cost_and_cashier_cannot_manage_products()
    {
        await SignInAs(RoleCodes.Storekeeper, "store");
        Assert.False(Ctx.Has(Permissions.CostProfitView));
        Assert.True(Ctx.Has(Permissions.ProductsManage));

        await SignInAs(RoleCodes.Cashier, "cash");
        Assert.False(Ctx.Has(Permissions.ProductsManage));
        await Assert.ThrowsAsync<PermissionDeniedException>(() =>
            Svc<EntityDB.ServicesFolder.MasterFolder.ProductDataServices>().Save(new Domain.Models.Product { Name = "x" }));
    }

    [Fact]
    public async Task Removing_a_permission_from_a_role_persists_across_restart()
    {
        await SignInAsAdmin();
        var roles = Svc<RoleDataServices>();
        var accountant = (await roles.List()).Single(r => r.SystemCode == RoleCodes.Accountant);
        var reduced = accountant.Permissions.Where(p => p != Permissions.Export).ToList();
        Assert.True((await roles.Save(accountant.Id, accountant.Name, reduced)).IsOk);

        // "Restart": migrations run again, then a fresh read.
        await using (var db = Factory.Create()) await db.Database.MigrateAsync();
        var again = (await roles.List()).Single(r => r.SystemCode == RoleCodes.Accountant);
        Assert.DoesNotContain(Permissions.Export, again.Permissions);
    }

    [Fact]
    public async Task Admin_role_permissions_are_fixed_and_system_roles_cannot_be_deleted()
    {
        await SignInAsAdmin();
        var roles = Svc<RoleDataServices>();
        var admin = (await roles.List()).Single(r => r.IsAdmin);
        Assert.True((await roles.Save(admin.Id, admin.Name, [])).IsOk);
        Assert.Equal(Permissions.All.Count, (await roles.List()).Single(r => r.IsAdmin).Permissions.Count);
        Assert.Equal(Utility.ResultCode.Rejected, (await roles.Delete(admin.Id)).Code);
    }
}
