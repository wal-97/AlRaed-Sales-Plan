using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Utility;

namespace EntityDB.ContextFolder;

/// <summary>Creates a short-lived context per operation.</summary>
public sealed class AppDbContextFactory(DbContextOptions<AppDbContext> options)
{
    public AppDbContext Create() => new(options);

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
