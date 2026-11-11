using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.HostBuilders;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Utility;

namespace AlRaedSales.Tests.Infrastructure;

/// <summary>
/// A throw-away database per test: AlRaedSales_Test_&lt;guid&gt; on the server in ALRAED_TEST_SERVER (default "."),
/// built with Migrate (so the seed runs exactly as in production) and dropped in DisposeAsync even on failure.
/// The working database AlRaedSales is never touched.
/// </summary>
public abstract class DbTest : IAsyncLifetime
{
    protected static string Server => Environment.GetEnvironmentVariable("ALRAED_TEST_SERVER") ?? ".";
    protected string DbName { get; } = "AlRaedSales_Test_" + Guid.NewGuid().ToString("N");
    protected ServiceProvider Services { get; private set; } = null!;
    protected UserContext Ctx => Services.GetRequiredService<UserContext>();
    protected AppDbContextFactory Factory => Services.GetRequiredService<AppDbContextFactory>();
    protected T Svc<T>() where T : notnull => Services.GetRequiredService<T>();

    public virtual async Task InitializeAsync()
    {
        Services = new ServiceCollection().AddAlRaedData(LocalSettings.Build(Server, DbName)).BuildServiceProvider();
        await using var db = Factory.Create();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await Services.DisposeAsync();
        SqlConnection.ClearAllPools();
        await using var cn = new SqlConnection(LocalSettings.Build(Server, "master"));
        await cn.OpenAsync();
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = $"IF DB_ID('{DbName}') IS NOT NULL BEGIN ALTER DATABASE [{DbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DbName}]; END";
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Creates the first admin and signs in as that admin.</summary>
    protected async Task SignInAsAdmin()
    {
        var users = Svc<UserDataServices>();
        var r = await users.CreateFirstAdmin("Admin", "admin", "Passw0rd!");
        Assert.True(r.IsOk, r.ToString());
        Assert.True((await users.SignIn("admin", "Passw0rd!")).IsOk);
    }

    /// <summary>Creates a user with the given seeded role and signs in as that user.</summary>
    protected async Task SignInAs(string roleCode, string logName = "user1")
    {
        var users = Svc<UserDataServices>();
        if (!await users.AnyUsers()) await SignInAsAdmin();
        else if (!Ctx.IsAdmin) Assert.True((await users.SignIn("admin", "Passw0rd!")).IsOk);
        await using var db = Factory.Create();
        var roleId = await db.Roles.Where(r => r.SystemCode == roleCode).Select(r => r.Id).SingleAsync();
        var saved = await users.Save(new UserEdit(0, logName, logName, roleId, true, "Passw0rd!"));
        Assert.True(saved.IsOk, saved.ToString());
        Assert.True((await users.SignIn(logName, "Passw0rd!")).IsOk);
    }
}
