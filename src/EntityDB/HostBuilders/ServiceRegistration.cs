using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.Extensions.DependencyInjection;

namespace EntityDB.HostBuilders;

public static class ServiceRegistration
{
    /// <summary>All data services are singletons; each method opens and disposes its own context.</summary>
    public static IServiceCollection AddAlRaedData(this IServiceCollection s, string connectionString)
    {
        s.AddSingleton(AppDbContextFactory.BuildOptions(connectionString));
        s.AddSingleton<AppDbContextFactory>();
        s.AddSingleton<UserContext>();
        s.AddSingleton<UserDataServices>();
        s.AddSingleton<QuickAccessDataServices>();
        s.AddSingleton<RoleDataServices>();
        s.AddSingleton<GroupDataServices>();
        s.AddSingleton<CompanyDataServices>();
        s.AddSingleton<ProductUnitNameDataServices>();
        s.AddSingleton<WarehouseDataServices>();
        s.AddSingleton<AccountDataServices>();
        s.AddSingleton<ExchangeRateDataServices>();
        s.AddSingleton<StoreProfileDataServices>();
        s.AddSingleton<ProductDataServices>();
        s.AddSingleton<ServicesFolder.Posting.DocumentService>();
        s.AddSingleton<ServicesFolder.Posting.InstallmentService>();
        s.AddSingleton<ServicesFolder.Posting.ReportService>();
        s.AddSingleton<ServicesFolder.Posting.CashBoxSalesDataServices>();
        s.AddSingleton<ServicesFolder.Posting.CashCountService>();
        s.AddSingleton<ServicesFolder.BackupService>();
        return s;
    }
}
