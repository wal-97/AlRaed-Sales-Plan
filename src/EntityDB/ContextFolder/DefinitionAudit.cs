using System.Globalization;
using System.Text;
using Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace EntityDB.ContextFolder;

/// <summary>
/// Changes to definitions (products and their units and prices, groups, companies, warehouses, accounts, users, roles and
/// their permissions, exchange rates, the store) are written to the audit log in the same save, so who changed or deleted
/// what and when is kept whichever screen or service made the change. Documents are audited by the posting service.
/// </summary>
public partial class AppDbContext
{
    /// <summary>The signed-in user the changes are recorded under; 0 (setup, sign-in, migrations) records nothing.</summary>
    public int AuditUserId { get; set; }

    private static readonly HashSet<Type> Audited =
    [
        typeof(Product), typeof(ProductUnit), typeof(ProductPrice), typeof(ProductGroup), typeof(Company), typeof(Warehouse),
        typeof(Account), typeof(User), typeof(Role), typeof(ExchangeRate), typeof(StoreProfile),
    ];

    /// <summary>Fields never shown: keys, links by id, stored secrets and bookkeeping columns.</summary>
    private static readonly HashSet<string> Hidden =
        ["Id", "PasswordHash", "PasswordSalt", "PasswordIterations", "CreatedAt", "SystemCode", "IsSystem", "Data", "Logo"];

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AddDefinitionAudit();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        AddDefinitionAudit();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void AddDefinitionAudit()
    {
        if (AuditUserId == 0) return;
        ChangeTracker.DetectChanges();
        var now = DateTime.Now;
        var entries = ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        foreach (var e in entries.Where(e => Audited.Contains(e.Metadata.ClrType)))
        {
            var (before, after) = Changes(e);
            if (e.State == EntityState.Modified && before.Length == 0 && after.Length == 0) continue;
            AuditLog.Add(new AuditEntry
            {
                UserId = AuditUserId, At = now, Action = e.State switch { EntityState.Added => "Create", EntityState.Deleted => "Delete", _ => "Update" },
                Entity = e.Metadata.ClrType.Name, Record = Cut(RecordName(e, entries), 300),
                Before = Cut(before, 4000), After = Cut(after, 4000),
            });
        }
        // A role's permissions are rows of their own: one entry per role, the keys taken away before, the keys granted after.
        foreach (var role in entries.Where(e => e.Entity is RolePermission).GroupBy(e => ((RolePermission)e.Entity).RoleId))
        {
            var removed = role.Where(e => e.State == EntityState.Deleted).Select(e => ((RolePermission)e.Entity).PermissionKey).ToList();
            var added = role.Where(e => e.State == EntityState.Added).Select(e => ((RolePermission)e.Entity).PermissionKey).ToList();
            if (removed.Count == 0 && added.Count == 0) continue;
            AuditLog.Add(new AuditEntry
            {
                UserId = AuditUserId, At = now, Action = "Update", Entity = nameof(Role), Record = Cut(RoleName(role.Key, entries), 300),
                Before = removed.Count == 0 ? null : "Permissions=" + string.Join(",", removed),
                After = added.Count == 0 ? null : "Permissions=" + string.Join(",", added),
            });
        }
    }

    /// <summary>
    /// The fields as "Field=value" lines: a new record keeps its before empty and a deleted one its after; an edit lists
    /// only the fields that changed. A new password is noted without any value.
    /// </summary>
    private static (string Before, string After) Changes(EntityEntry e)
    {
        var before = new StringBuilder();
        var after = new StringBuilder();
        foreach (var p in e.Properties)
        {
            var name = p.Metadata.Name;
            if (name is "PasswordHash")
            {
                if (e.State == EntityState.Modified && p.IsModified) after.Append("Password=*\n");
                continue;
            }
            if (Hidden.Contains(name) || name.EndsWith("Id", StringComparison.Ordinal) || p.Metadata.IsShadowProperty()) continue;
            switch (e.State)
            {
                case EntityState.Added:
                    if (Value(p.CurrentValue) is { Length: > 0 } added) after.Append(name).Append('=').Append(added).Append('\n');
                    break;
                case EntityState.Deleted:
                    if (Value(p.OriginalValue) is { Length: > 0 } gone) before.Append(name).Append('=').Append(gone).Append('\n');
                    break;
                default:
                    if (!p.IsModified || Equals(p.OriginalValue, p.CurrentValue)) break;
                    before.Append(name).Append('=').Append(Value(p.OriginalValue)).Append('\n');
                    after.Append(name).Append('=').Append(Value(p.CurrentValue)).Append('\n');
                    break;
            }
        }
        return (before.ToString().TrimEnd('\n'), after.ToString().TrimEnd('\n'));
    }

    /// <summary>Values in a fixed form the screen can read back: enums as "Type.Value", numbers invariant, dates yyyy/MM/dd.</summary>
    private static string Value(object? v) => v switch
    {
        null => "",
        Enum en => $"{en.GetType().Name}.{en}",
        bool b => b ? "true" : "false",
        decimal d => d.ToString("0.####", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString()?.Replace('\n', ' ') ?? "",
    };

    /// <summary>The record's name; a unit or a price names its product (and unit) from the entities saved with it.</summary>
    private string RecordName(EntityEntry e, List<EntityEntry> all) => e.Entity switch
    {
        Product p => p.Name,
        ProductUnit u => $"{ProductName(u.ProductId, u.Product, all)} / {u.Name}",
        ProductPrice pr => all.Select(x => x.Entity).OfType<ProductUnit>().FirstOrDefault(u => u.Id == pr.ProductUnitId || u.Prices.Contains(pr))
            is { } unit ? $"{ProductName(unit.ProductId, unit.Product, all)} / {unit.Name}" : UnitName(pr.ProductUnitId),
        ProductGroup g => g.Name,
        Company c => c.Name,
        Warehouse w => w.Name,
        Account a => a.Name,
        User u => $"{u.Name} ({u.LogName})",
        Role r => r.Name,
        ExchangeRate x => x.Date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
        StoreProfile s => s.Name,
        _ => "",
    };

    private string ProductName(int id, Product? nav, List<EntityEntry> all) =>
        nav?.Name ?? all.Select(x => x.Entity).OfType<Product>().FirstOrDefault(p => p.Id == id || p.Units.Any(u => u.ProductId == id))?.Name
        ?? Products.AsNoTracking().Where(p => p.Id == id).Select(p => p.Name).FirstOrDefault() ?? "#" + id;

    /// <summary>A price saved without its unit loaded: the product and unit names read from the database.</summary>
    private string UnitName(int unitId) =>
        ProductUnits.AsNoTracking().Where(u => u.Id == unitId).Select(u => u.Product!.Name + " / " + u.Name).FirstOrDefault() ?? "#" + unitId;

    private string RoleName(int roleId, List<EntityEntry> all) =>
        all.Select(x => x.Entity).OfType<Role>().FirstOrDefault(r => r.Id == roleId)?.Name
        ?? Roles.Local.FirstOrDefault(r => r.Id == roleId)?.Name
        ?? Roles.AsNoTracking().Where(r => r.Id == roleId).Select(r => r.Name).FirstOrDefault() ?? "#" + roleId;

    private static string? Cut(string? s, int max) => string.IsNullOrEmpty(s) ? null : s.Length <= max ? s : s[..max];
}
