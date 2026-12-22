using Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace EntityDB.ContextFolder;

public partial class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<ProductGroup> ProductGroups => Set<ProductGroup>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductExpiryBatch> ProductExpiryBatches => Set<ProductExpiryBatch>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<ProductUnitName> ProductUnitNames => Set<ProductUnitName>();
    public DbSet<ProductUnit> ProductUnits => Set<ProductUnit>();
    public DbSet<ProductPrice> ProductPrices => Set<ProductPrice>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<StoreProfile> StoreProfiles => Set<StoreProfile>();
    public DbSet<Sequence> Sequences => Set<Sequence>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentLine> DocumentLines => Set<DocumentLine>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<BatchBalance> BatchBalances => Set<BatchBalance>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<AccountBalance> AccountBalances => Set<AccountBalance>();
    public DbSet<PaymentApplication> PaymentApplications => Set<PaymentApplication>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<PlanDue> PlanDues => Set<PlanDue>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<CashCount> CashCounts => Set<CashCount>();
    public DbSet<QuickAccessItem> QuickAccessItems => Set<QuickAccessItem>();
    public DbSet<UserQuickAccess> UserQuickAccess => Set<UserQuickAccess>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // Money and quantities: 4 decimal places everywhere (display rounding happens in the UI only).
        b.Properties<decimal>().HavePrecision(18, 4);
        b.Properties<decimal?>().HavePrecision(18, 4);
        b.Properties<string>().HaveMaxLength(400);
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<User>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.Property(x => x.LogName).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.LogName).IsUnique();
            e.Property(x => x.PasswordHash).HasMaxLength(64);
            e.Property(x => x.PasswordSalt).HasMaxLength(32);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("SYSDATETIME()");
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId);
        });

        m.Entity<Role>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.SystemCode).HasMaxLength(30);
            e.HasIndex(x => x.SystemCode).IsUnique().HasFilter("[SystemCode] IS NOT NULL");
            e.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId);
        });

        m.Entity<RolePermission>(e =>
        {
            e.HasKey(x => new { x.RoleId, x.PermissionKey });
            e.Property(x => x.PermissionKey).HasMaxLength(60);
        });

        m.Entity<ProductGroup>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Color).HasMaxLength(9);
        });

        m.Entity<Company>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        m.Entity<Product>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasIndex(x => x.Name);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.HasOne(x => x.Group).WithMany().HasForeignKey(x => x.GroupId);
            e.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId);
            e.HasMany(x => x.Units).WithOne(x => x.Product).HasForeignKey(x => x.ProductId);
            e.HasMany(x => x.ExpiryBatches).WithOne(x => x.Product).HasForeignKey(x => x.ProductId);
            e.HasOne(x => x.Image).WithOne(x => x.Product).HasForeignKey<ProductImage>(x => x.ProductId);
            e.ToTable(t => t.HasCheckConstraint("CK_Products_AlertSettings",
                "[MinimumQuantityAlertValue] >= 0 AND [MaximumQuantityAlertValue] >= 0 AND "
                + "[SafetyStockAlertValue] >= 0 AND [StagnationAlertDays] >= 0 AND [MonthlySalesTargetValue] >= 0 AND "
                + "([MinimumQuantityAlertEnabled] = 0 OR [MaximumQuantityAlertEnabled] = 0 "
                + "OR [MaximumQuantityAlertValue] > [MinimumQuantityAlertValue]) AND "
                + "([MinimumQuantityAlertEnabled] = 0 OR [SafetyStockAlertEnabled] = 0 "
                + "OR [SafetyStockAlertValue] <= [MinimumQuantityAlertValue])"));
        });

        m.Entity<ProductImage>(e =>
        {
            e.HasKey(x => x.ProductId);
            e.Property(x => x.ProductId).ValueGeneratedNever();
            e.Property(x => x.Data).HasColumnType("varbinary(max)");
        });

        m.Entity<ProductExpiryBatch>(e =>
        {
            e.Property(x => x.BatchNo).HasMaxLength(60);
            e.Property(x => x.ExpiryDate).HasColumnType("date");
            e.HasIndex(x => new { x.ProductId, x.BatchNo }).IsUnique().HasFilter("[BatchNo] IS NOT NULL");
        });

        m.Entity<ProductUnitName>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        m.Entity<ProductUnit>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60).IsRequired();
            e.Property(x => x.Barcode).HasMaxLength(64);
            // An active barcode belongs to exactly one packaging. Deactivating a product does not free it.
            e.HasIndex(x => x.Barcode).IsUnique().HasFilter("[IsActive] = 1 AND [Barcode] IS NOT NULL");
            // Exactly one base unit per product.
            e.HasIndex(x => x.ProductId).IsUnique().HasFilter("[IsBase] = 1").HasDatabaseName("IX_ProductUnits_OneBase");
            e.ToTable(t => t.HasCheckConstraint("CK_ProductUnits_Factor", "[Factor] > 0"));
            e.HasMany(x => x.Prices).WithOne().HasForeignKey(x => x.ProductUnitId);
        });

        m.Entity<ProductPrice>(e =>
        {
            e.HasIndex(x => new { x.ProductUnitId, x.PriceKind, x.PriceLevel, x.Currency }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_ProductPrices_Value", "[Value] >= 0"));
        });

        m.Entity<Warehouse>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(150).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.SystemCode).HasMaxLength(30);
            e.HasIndex(x => x.SystemCode).IsUnique().HasFilter("[SystemCode] IS NOT NULL");
            e.HasIndex(x => x.IsDefault).IsUnique().HasFilter("[IsDefault] = 1").HasDatabaseName("IX_Warehouses_OneDefault");
        });

        m.Entity<Account>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.Kind, x.Name }).IsUnique();
            e.Property(x => x.SystemCode).HasMaxLength(30);
            e.HasIndex(x => x.SystemCode).IsUnique().HasFilter("[SystemCode] IS NOT NULL");
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.ToTable(t => t.HasCheckConstraint("CK_Accounts_CreditLimit", "[CreditLimit] IS NULL OR [CreditLimit] >= 0"));
        });

        m.Entity<StoreProfile>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Phone).HasMaxLength(50);
            e.Property(x => x.Address).HasMaxLength(400);
            e.Property(x => x.InvoiceFooter).HasMaxLength(500);
        });
        m.Entity<ExchangeRate>(e =>
        {
            e.Property(x => x.Date).HasColumnType("date");
            e.HasIndex(x => x.Date).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_ExchangeRates_Rate", "[UsdToIqd] > 0"));
        });

        m.Entity<Sequence>(e =>
        {
            e.HasKey(x => x.DocumentType);
            e.Property(x => x.DocumentType).ValueGeneratedNever();
        });

        m.Entity<User>().HasOne<Account>().WithMany().HasForeignKey(x => x.CashBoxId);

        m.Entity<Document>(e =>
        {
            e.Property(x => x.Date).HasColumnType("date");
            e.HasIndex(x => new { x.Type, x.Number }).IsUnique().HasFilter("[Number] IS NOT NULL");
            e.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
            e.Property(x => x.IdempotencyKey).HasMaxLength(64);
            e.Property(x => x.CustomerName).HasMaxLength(200);
            e.Property(x => x.CustomerPhone).HasMaxLength(40);
            e.Property(x => x.CustomerAddress).HasMaxLength(300);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("SYSDATETIME()");
            e.HasIndex(x => new { x.Type, x.Date });
            e.HasIndex(x => x.AccountId);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId);
            e.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
            e.HasOne(x => x.TargetWarehouse).WithMany().HasForeignKey(x => x.TargetWarehouseId);
            e.HasOne(x => x.CashBox).WithMany().HasForeignKey(x => x.CashBoxId);
            e.HasOne(x => x.TargetAccount).WithMany().HasForeignKey(x => x.TargetAccountId);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.SourceDocumentId);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.ReversalOfId);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.DocumentId);
            e.HasMany(x => x.Applications).WithOne().HasForeignKey(x => x.VoucherId);
        });

        m.Entity<DocumentLine>(e =>
        {
            e.Property(x => x.BatchNo).HasMaxLength(60);
            e.Property(x => x.ExpiryDate).HasColumnType("date");
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
            e.HasOne(x => x.Unit).WithMany().HasForeignKey(x => x.UnitId);
            e.HasOne(x => x.Batch).WithMany().HasForeignKey(x => x.BatchId);
            e.HasOne<DocumentLine>().WithMany().HasForeignKey(x => x.SourceLineId);
        });

        m.Entity<StockBatch>(e =>
        {
            e.Property(x => x.BatchNo).HasMaxLength(60).IsRequired();
            e.Property(x => x.ExpiryDate).HasColumnType("date");
            e.HasIndex(x => new { x.ProductId, x.BatchNo }).IsUnique();
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId);
        });

        m.Entity<StockBalance>(e =>
        {
            e.HasKey(x => new { x.ProductId, x.WarehouseId });
            // No negative stock in this version (the moving average breaks with negative quantities).
            e.ToTable(t => t.HasCheckConstraint("CK_StockBalances_Quantity", "[Quantity] >= 0"));
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId);
        });

        m.Entity<BatchBalance>(e =>
        {
            e.HasKey(x => new { x.BatchId, x.WarehouseId });
            e.ToTable(t => t.HasCheckConstraint("CK_BatchBalances_Quantity", "[Quantity] >= 0"));
            e.HasOne<StockBatch>().WithMany().HasForeignKey(x => x.BatchId);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId);
        });

        m.Entity<StockMovement>(e =>
        {
            e.HasIndex(x => new { x.ProductId, x.WarehouseId });
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId);
            e.HasOne<DocumentLine>().WithMany().HasForeignKey(x => x.DocumentLineId);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId);
            e.HasOne<StockBatch>().WithMany().HasForeignKey(x => x.BatchId);
            e.HasOne<StockMovement>().WithMany().HasForeignKey(x => x.ReversalOfId);
        });

        m.Entity<JournalEntry>(e =>
        {
            e.Property(x => x.Date).HasColumnType("date");
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId);
            e.HasOne<JournalEntry>().WithMany().HasForeignKey(x => x.ReversalOfId);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.EntryId);
        });

        m.Entity<JournalLine>(e =>
        {
            e.HasIndex(x => new { x.AccountId, x.Currency });
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
            e.ToTable(t => t.HasCheckConstraint("CK_JournalLines_Sides", "[Debit] >= 0 AND [Credit] >= 0"));
        });

        m.Entity<AccountBalance>(e =>
        {
            e.HasKey(x => new { x.AccountId, x.Currency });
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
        });

        m.Entity<PaymentApplication>(e =>
        {
            e.HasIndex(x => x.DocumentId);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId);
            e.HasOne<PlanDue>().WithMany().HasForeignKey(x => x.PlanDueId);
        });

        m.Entity<Plan>(e =>
        {
            e.Property(x => x.GuarantorName).HasColumnName("Guarantor").HasMaxLength(200);
            e.Property(x => x.GuarantorPhone).HasMaxLength(50);
            e.Property(x => x.GuarantorAddress).HasMaxLength(400);
            e.Property(x => x.FirstDueDate).HasColumnType("date");
            e.HasIndex(x => x.SaleDocumentId).IsUnique().HasFilter("[IsCancelled] = 0");
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.SaleDocumentId);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DownPaymentVoucherId);
            e.HasMany(x => x.Dues).WithOne().HasForeignKey(x => x.PlanId);
        });

        m.Entity<PlanDue>(e =>
        {
            e.Property(x => x.DueDate).HasColumnType("date");
            e.ToTable(t => t.HasCheckConstraint("CK_PlanDues_Settled", "[Paid] >= 0 AND [Discounted] >= 0 AND [Paid] + [Discounted] <= [Amount]"));
        });
        m.Entity<DocumentLine>().ToTable(t => t.HasCheckConstraint("CK_DocumentLines_Quantity", "[Quantity] <> 0"));

        m.Entity<CashCount>(e =>
        {
            e.Property(x => x.Notes).HasMaxLength(500);
            e.HasOne(x => x.CashBox).WithMany().HasForeignKey(x => x.CashBoxId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasIndex(x => new { x.CashBoxId, x.CountedAt });
        });

        m.Entity<AuditEntry>(e =>
        {
            e.ToTable("AuditLog");
            e.Property(x => x.Action).HasMaxLength(60);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.Before).HasMaxLength(4000);
            e.Property(x => x.After).HasMaxLength(4000);
            e.Property(x => x.Entity).HasMaxLength(60);
            e.Property(x => x.Record).HasMaxLength(300);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId);
        });

        m.Entity<QuickAccessItem>(e =>
        {
            e.Property(x => x.CategoryKey).HasMaxLength(50).IsRequired();
            e.Property(x => x.NameKey).HasMaxLength(100).IsRequired();
            e.Property(x => x.IconKey).HasMaxLength(50).IsRequired();
            e.Property(x => x.ColorHex).HasColumnType("char(7)").HasMaxLength(7).IsRequired();
            e.Property(x => x.FormKey).HasMaxLength(100).IsRequired();
            e.Property(x => x.PermissionKey).HasMaxLength(60);
            e.HasIndex(x => x.FormKey).IsUnique();
        });

        m.Entity<UserQuickAccess>(e =>
        {
            e.HasKey(x => new { x.UserId, x.ItemId });
            e.HasIndex(x => new { x.UserId, x.SortOrder });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
            e.HasOne<QuickAccessItem>().WithMany().HasForeignKey(x => x.ItemId);
        });

        // ProductUnits.ProductId: a plain index for the FK (the filtered one serves the one-base rule only).
        m.Entity<ProductUnit>().HasIndex(x => x.ProductId, "IX_ProductUnits_ProductId");

        // Deleting anything that is referenced must fail in the database, for every table now and later.
        foreach (var fk in m.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }
}
