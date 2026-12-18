using Domain.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Utility;

namespace EntityDB.ContextFolder;

/// <summary>Creates a short-lived context per operation.</summary>
public sealed class AppDbContextFactory(DbContextOptions<AppDbContext> options, UserContext? user = null)
{
    /// <summary>A context that records changes to definitions in the audit log under the signed-in user (none before sign-in).</summary>
    public AppDbContext Create() => new(options) { AuditUserId = user?.UserId ?? 0 };

    public static DbContextOptions<AppDbContext> BuildOptions(string connectionString) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString, o => o.CommandTimeout(60))
            .Options;
}

/// <summary>Used by dotnet-ef only.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(AppDbContextFactory.BuildOptions(LocalSettings.Build(".", "AlRaedSales_Design")));
}
