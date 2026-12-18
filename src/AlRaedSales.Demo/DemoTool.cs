using Domain;
using System.Text.Json;
using Domain.Models;
using Domain.Security;
using EntityDB.ContextFolder;
using EntityDB.HostBuilders;
using EntityDB.ServicesFolder.MasterFolder;
using EntityDB.ServicesFolder.Posting;
using EntityDB.ServicesFolder.UserFolder;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Utility;

namespace AlRaedSales.Demo;

public sealed class DemoException(string message) : Exception(message);

/// <summary>
/// Seeds, exercises and removes the demo data. The database name is fixed: the tool cannot be pointed at the working
/// database or any other. Everything it adds goes through the same services as the program (permissions, posting
/// rules, the books), signed in as the demo administrator.
/// </summary>
public sealed partial class DemoTool(string server)
{
    public const string Database = "AlRaedSales_Demo";

    private readonly DemoData _data = JsonSerializer.Deserialize<DemoData>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "demo-data.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    private ServiceProvider? _services;
    private T Svc<T>() where T : notnull => _services!.GetRequiredService<T>();
    private AppDbContextFactory Factory => Svc<AppDbContextFactory>();

    /// <summary>Creates the demo database if missing (migrations and their seed, as the program does) and signs in.</summary>
    private async Task Open(bool create)
    {
        if (!create && !await Exists()) throw new DemoException($"{Database} does not exist: run seed first.");
        _services = new ServiceCollection().AddAlRaedData(LocalSettings.Build(server, Database)).BuildServiceProvider();
        await using (var db = Factory.Create())
        {
            if (db.Database.GetDbConnection().Database != Database) throw new DemoException("refusing a database other than " + Database);
            await db.Database.MigrateAsync();
        }
        var users = Svc<UserDataServices>();
        if (!await users.AnyUsers())
            Ok(await users.CreateFirstAdmin(_data.Admin.Name, _data.Admin.LogName, _data.Admin.Password), "demo administrator");
        var signIn = await users.SignIn(_data.Admin.LogName, _data.Admin.Password);
        if (!signIn.IsOk)
            throw new DemoException($"cannot sign in as {_data.Admin.LogName} on {Database} ({signIn.Detail}): it was created by hand; remove it and seed again");
    }

    private async Task<bool> Exists()
    {
        await using var cn = new SqlConnection(LocalSettings.Build(server, "master"));
        await cn.OpenAsync();
        await using var cmd = new SqlCommand("SELECT DB_ID(@d)", cn);
        cmd.Parameters.AddWithValue("@d", Database);
        return await cmd.ExecuteScalarAsync() is not DBNull and not null;
    }

    /// <summary>Drops the demo database, and only it (its name is a constant of this tool).</summary>
    public async Task Remove()
    {
        if (!await Exists())
        {
            Console.WriteLine($"{Database} does not exist: nothing to remove.");
            return;
        }
        SqlConnection.ClearAllPools();
        await using var cn = new SqlConnection(LocalSettings.Build(server, "master"));
        await cn.OpenAsync();
        await using var cmd = new SqlCommand(
            $"ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Database}];", cn);
        await cmd.ExecuteNonQueryAsync();
        Console.WriteLine($"{Database} dropped: every demo record is gone. The working database was not touched.");
    }

    /// <summary>Adds the demo data once (a second run finds it and stops).</summary>
    public async Task Seed()
    {
        await Open(create: true);
        if ((await Svc<ProductDataServices>().Search(_data.Products[0].Name)).Count > 0)
        {
            Console.WriteLine($"{Database}: the demo data is already there. Use remove --yes, then seed, to start again.");
            return;
        }
        var group = Ok(await Svc<GroupDataServices>().Save(new ProductGroup { Name = _data.Group }), "group");
        var company = Ok(await Svc<CompanyDataServices>().Save(new Company { Name = _data.Company }), "company");
        var accounts = Svc<AccountDataServices>();
        Ok(await accounts.Save(new Account { Name = _data.CashBox, Kind = AccountKind.CashBox }), "cash box");

        foreach (var p in _data.Products)
        {
            var product = new Product
            {
                Name = p.Name, Kind = Enum.Parse<ProductKind>(p.Kind), GroupId = group, CompanyId = company,
                Units = p.Units.Select((u, i) => new ProductUnit
                {
                    Name = u.Name, Factor = u.Factor, Barcode = u.Barcode, IsBase = i == 0,
                    Prices =
                    [
                        Price(ProductPriceKind.Sale, PriceLevel.Retail, u.Retail),
                        Price(ProductPriceKind.Sale, PriceLevel.Wholesale, u.Wholesale),
                        Price(ProductPriceKind.Sale, PriceLevel.Installment, u.Installment),
                        .. u.Purchase > 0 ? [Price(ProductPriceKind.Purchase, PriceLevel.Retail, u.Purchase)] : Array.Empty<ProductPrice>(),
                    ],
                }).ToList(),
            };
            Ok(await Svc<ProductDataServices>().Save(product), p.Name);
        }

        foreach (var (people, kind, sign) in new[] { (_data.Customers, AccountKind.Customer, 1m), (_data.Suppliers, AccountKind.Supplier, -1m) })
            foreach (var a in people)
            {
                var id = Ok(await accounts.Save(new Account { Name = a.Name, Kind = kind, Phone = a.Phone }), a.Name);
                if (a.Opening != 0)
                    await Post(new Document { Type = DocumentType.AccountOpening, AccountId = id, Amount = sign * a.Opening });
            }

        var lines = new List<DocumentLine>();
        foreach (var p in _data.Products.Where(p => p.Opening is not null))
        {
            var (productId, units, _) = await ProductUnits(p.Name);
            lines.Add(new DocumentLine { ProductId = productId, UnitId = units[p.Opening!.Unit], Quantity = p.Opening.Quantity, Price = p.Opening.Cost });
        }
        await Post(new Document { Type = DocumentType.OpeningStock, WarehouseId = await MainWarehouse(), Lines = lines });

        await CheckBooks();
        Console.WriteLine($"{Database}: demo data added ({_data.Products.Count} products, {_data.Customers.Count} customers, "
                          + $"{_data.Suppliers.Count} suppliers, opening balances and opening stock). Every name carries \"{_data.Marker}\".");
        Console.WriteLine($"Open it in the program with ALRAED_DATABASE={Database}, signing in as {_data.Admin.LogName} / {_data.Admin.Password}.");
    }

    private static ProductPrice Price(ProductPriceKind kind, PriceLevel level, decimal value) =>
        new() { PriceKind = kind, PriceLevel = level, Currency = Currency.IQD, Value = value, IsManual = true };

    // ── helpers shared with the scenarios ─────────────────────────

    private static int Ok(Result<int> r, string what) =>
        r.IsOk ? r.Value : throw new DemoException($"{what}: {r.Code} {r.Detail}");

    private static void Ok(Result r, string what)
    {
        if (!r.IsOk) throw new DemoException($"{what}: {r.Code} {r.Detail}");
    }

    /// <summary>Saves and posts a document; returns it as stored.</summary>
    private async Task<Document> Post(Document d)
    {
        var docs = Svc<DocumentService>();
        var id = Ok(await docs.SaveDraft(d), $"save {d.Type}");
        var posted = await docs.Post(id, Guid.NewGuid().ToString("N"));
        if (!posted.IsOk) throw new DemoException($"post {d.Type}: {posted.Code} {posted.Detail}");
        return (await docs.Get(id))!;
    }

    /// <summary>A product's id and its unit ids, by unit name (as in the data file) and by factor (as the scenarios use them).</summary>
    private async Task<(int Id, Dictionary<string, int> ByName, Dictionary<decimal, int> ByFactor)> ProductUnits(string name)
    {
        await using var db = Factory.Create();
        var p = await db.Products.AsNoTracking().Include(x => x.Units).SingleAsync(x => x.Name == name);
        return (p.Id, p.Units.ToDictionary(u => u.Name, u => u.Id), p.Units.ToDictionary(u => u.Factor, u => u.Id));
    }

    private async Task<int> MainWarehouse()
    {
        await using var db = Factory.Create();
        return await db.Warehouses.Where(w => w.SystemCode == SystemWarehouses.Main).Select(w => w.Id).SingleAsync();
    }

    private async Task<int> AccountId(string name)
    {
        await using var db = Factory.Create();
        return await db.Accounts.Where(a => a.Name == name).Select(a => a.Id).SingleAsync();
    }

    private async Task<int> SystemAccount(string code)
    {
        await using var db = Factory.Create();
        return await db.Accounts.Where(a => a.SystemCode == code).Select(a => a.Id).SingleAsync();
    }

    private async Task<decimal> Balance(int account)
    {
        await using var db = Factory.Create();
        return await db.AccountBalances.Where(b => b.AccountId == account && b.Currency == Currency.IQD)
            .Select(b => (decimal?)b.Balance).SingleOrDefaultAsync() ?? 0;
    }

    /// <summary>Quantity in base units and value (dinars) of a product in all warehouses.</summary>
    private async Task<(decimal Qty, decimal Value)> Stock(int product)
    {
        await using var db = Factory.Create();
        var rows = await db.StockBalances.Where(b => b.ProductId == product).ToListAsync();
        return (rows.Sum(r => r.Quantity), rows.Sum(r => r.Value));
    }

    /// <summary>
    /// The books after every step: debits equal credits in each currency, each account balance equals its journal,
    /// and no stock is negative. A failure stops the tool.
    /// </summary>
    private async Task CheckBooks()
    {
        await using var db = Factory.Create();
        var sides = await db.JournalLines.GroupBy(l => l.Currency)
            .Select(g => new { g.Key, D = g.Sum(x => x.Debit), C = g.Sum(x => x.Credit) }).ToListAsync();
        foreach (var s in sides.Where(s => s.D != s.C)) throw new DemoException($"books: {s.Key} debit {s.D} != credit {s.C}");
        var journal = await db.JournalLines.GroupBy(l => new { l.AccountId, l.Currency })
            .Select(g => new { g.Key.AccountId, g.Key.Currency, B = g.Sum(x => x.Debit - x.Credit) }).ToListAsync();
        var balances = await db.AccountBalances.ToListAsync();
        foreach (var j in journal.Where(j => balances.SingleOrDefault(b => b.AccountId == j.AccountId && b.Currency == j.Currency)?.Balance != j.B && j.B != 0))
            throw new DemoException($"books: account {j.AccountId} {j.Currency} balance does not match its journal");
        if (await db.StockBalances.AnyAsync(b => b.Quantity < 0)) throw new DemoException("books: negative stock");
    }
}

public sealed record DemoData(string Marker, DemoAdmin Admin, string Group, string Company, string CashBox,
    List<DemoProduct> Products, List<DemoAccount> Customers, List<DemoAccount> Suppliers);
public sealed record DemoAdmin(string Name, string LogName, string Password);
public sealed record DemoProduct(string Name, string Kind, List<DemoUnit> Units, DemoOpening? Opening);
public sealed record DemoUnit(string Name, decimal Factor, string? Barcode, decimal Retail, decimal Wholesale, decimal Installment, decimal Purchase);
public sealed record DemoOpening(string Unit, decimal Quantity, decimal Cost);
public sealed record DemoAccount(string Name, string? Phone, decimal Opening);
