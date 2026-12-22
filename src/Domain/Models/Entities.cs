using Utility;

namespace Domain.Models;

// Master data. No soft delete: an entity is either deactivated (IsActive = false)
// or physically deleted when nothing references it (the database enforces this via Restrict FKs).

public class User
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string LogName { get; set; } = "";
    public byte[] PasswordHash { get; set; } = [];
    public byte[] PasswordSalt { get; set; } = [];
    public int PasswordIterations { get; set; }
    public bool IsActive { get; set; } = true;
    public int RoleId { get; set; }
    public Role? Role { get; set; }
    /// <summary>A cashier's own cash box: receipts by a user with a cash box go only to it (docs/01 §4).</summary>
    public int? CashBoxId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Role
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Set for the four seeded roles (admin, cashier, storekeeper, accountant); those cannot be deleted.</summary>
    public string? SystemCode { get; set; }
    public List<RolePermission> Permissions { get; set; } = [];
}

public class RolePermission
{
    public int RoleId { get; set; }
    public string PermissionKey { get; set; } = "";
}

public class ProductGroup
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#607D8B";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Company
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public ProductKind Kind { get; set; } = ProductKind.Standard;
    public int? GroupId { get; set; }
    public ProductGroup? Group { get; set; }
    public int? CompanyId { get; set; }
    public Company? Company { get; set; }
    public Currency CostCurrency { get; set; } = Currency.IQD;
    public Currency SaleCurrency { get; set; } = Currency.IQD;
    public ProductCostMethod CostMethod { get; set; } = ProductCostMethod.MovingAverage;
    public bool TrackBatches { get; set; }
    public bool ShowInCashier { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
    public bool ExpiryEnabled { get; set; }
    public int ExpiryAlertDays { get; set; }
    public ExpiryMode ExpiryMode { get; set; } = ExpiryMode.Single;
    public ExpiryBatchType ExpiryBatchType { get; set; } = ExpiryBatchType.ExpiryAndBatchNumber;
    public ExpiryDateFormat ExpiryDateFormat { get; set; } = ExpiryDateFormat.YearMonthDay;
    public ExpiryWithdrawalMethod ExpiryWithdrawalMethod { get; set; } = ExpiryWithdrawalMethod.ManualSelection;
    public DateOnly? SingleExpiryDate { get; set; }
    public bool MinimumQuantityAlertEnabled { get; set; }
    public decimal MinimumQuantityAlertValue { get; set; }
    public bool MaximumQuantityAlertEnabled { get; set; }
    public decimal MaximumQuantityAlertValue { get; set; }
    public bool SafetyStockAlertEnabled { get; set; }
    public decimal SafetyStockAlertValue { get; set; }
    public bool StagnationAlertEnabled { get; set; }
    public int StagnationAlertDays { get; set; }
    public bool MonthlySalesTargetEnabled { get; set; }
    public decimal MonthlySalesTargetValue { get; set; }
    public List<ProductUnit> Units { get; set; } = [];
    public List<ProductExpiryBatch> ExpiryBatches { get; set; } = [];
    /// <summary>Optional picture in its own table, so product lists never load it.</summary>
    public ProductImage? Image { get; set; }
}

public class ProductImage
{
    /// <summary>Also the primary key: one picture per product.</summary>
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    /// <summary>JPEG bytes, already scaled down by the client.</summary>
    public byte[] Data { get; set; } = [];
}

public class ProductExpiryBatch
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public string? BatchNo { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public decimal AllocatedQuantity { get; set; }
}

public class ProductUnitName
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public class ProductUnit
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public string Name { get; set; } = "";
    /// <summary>How many base units this packaging holds. Base unit = 1.</summary>
    public decimal Factor { get; set; } = 1;
    public string? Barcode { get; set; }
    public bool IsBase { get; set; }
    public bool IsActive { get; set; } = true;
    public List<ProductPrice> Prices { get; set; } = [];
}

public class ProductPrice
{
    public int Id { get; set; }
    public int ProductUnitId { get; set; }
    public ProductPriceKind PriceKind { get; set; } = ProductPriceKind.Sale;
    public PriceLevel PriceLevel { get; set; }
    public Currency Currency { get; set; }
    public decimal Value { get; set; }
    public bool IsManual { get; set; }
}

public class Warehouse
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public WarehouseKind Kind { get; set; } = WarehouseKind.Sellable;
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public string? SystemCode { get; set; }
}

public class Account
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public AccountKind Kind { get; set; }
    public bool IsSystem { get; set; }
    public string? SystemCode { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
    public PriceLevel? DefaultPriceLevel { get; set; }
    /// <summary>A customer's credit limit in dinars (dollars counted at the day's rate); null = no limit. Crossing it warns
    /// before posting, it does not block.</summary>
    public decimal? CreditLimit { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>The shop printed at the top of every printout. One row (Id 1); empty until the administrator fills it.</summary>
public class StoreProfile
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? Address { get; set; }
    /// <summary>A short line printed under every document, such as a return policy or a thank-you note.</summary>
    public string? InvoiceFooter { get; set; }
    /// <summary>The shop's logo (PNG or JPEG, at most 512 KB), printed at the top of documents and reports; null = none.</summary>
    public byte[]? Logo { get; set; }
    /// <summary>A credit sale that would take a customer past their credit limit is refused (false: it asks first and may go on).</summary>
    public bool RefuseOverCreditLimit { get; set; }
}

public class ExchangeRate
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public decimal UsdToIqd { get; set; }
}

public class Sequence
{
    public DocumentType DocumentType { get; set; }
    public long Next { get; set; } = 1;
}
