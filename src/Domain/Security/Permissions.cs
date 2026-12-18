namespace Domain.Security;

/// <summary>
/// Permission keys. Persisted as text in RolePermissions; never rename a key —
/// add a new one with its default grants in its own migration.
/// </summary>
public static class Permissions
{
    public const string UsersManage = "Users.Manage";
    public const string SettingsManage = "Settings.Manage";
    public const string ProductsManage = "Products.Manage";
    public const string WarehousesManage = "Warehouses.Manage";
    public const string AccountsManage = "Accounts.Manage";
    public const string SalesPost = "Sales.Post";
    public const string ReceiptPost = "Receipt.Post";
    public const string StockPost = "Stock.Post";
    public const string PurchasesPost = "Purchases.Post";
    public const string VouchersPost = "Vouchers.Post";
    public const string InstallmentsManage = "Installments.Manage";
    public const string ReportsView = "Reports.View";
    public const string Print = "Print";
    public const string PriceEdit = "Price.Edit";
    public const string PostingCancel = "Posting.Cancel";
    public const string Export = "Export";
    public const string CostProfitView = "CostProfit.View";
    /// <summary>Discount on installment dues: its own permission (docs/01 §3), granted to no role by default.</summary>
    public const string InstallmentsDiscount = "Installments.Discount";
    /// <summary>Account transfer vouchers; granted to the accountant and the cashier by default (migration AccountTransfer).</summary>
    public const string AccountTransferPost = "Vouchers.Transfer";

    public static readonly IReadOnlyList<string> All =
    [
        UsersManage, SettingsManage, ProductsManage, WarehousesManage, AccountsManage,
        SalesPost, ReceiptPost, StockPost, PurchasesPost, VouchersPost, InstallmentsManage,
        ReportsView, Print, PriceEdit, PostingCancel, Export, CostProfitView, InstallmentsDiscount, AccountTransferPost,
    ];
}

/// <summary>The one map from document type to the permission that creates and posts it.</summary>
public static class DocumentPermissions
{
    public static string For(Utility.DocumentType t) => t switch
    {
        Utility.DocumentType.Sale or Utility.DocumentType.SaleReturn or Utility.DocumentType.Quotation => Permissions.SalesPost,
        Utility.DocumentType.Purchase or Utility.DocumentType.PurchaseReturn => Permissions.PurchasesPost,
        Utility.DocumentType.OpeningStock or Utility.DocumentType.StockIn or Utility.DocumentType.StockOut or Utility.DocumentType.Transfer
            or Utility.DocumentType.Damage or Utility.DocumentType.StockAdjustment => Permissions.StockPost,
        Utility.DocumentType.Receipt => Permissions.ReceiptPost,
        Utility.DocumentType.Payment or Utility.DocumentType.Expense or Utility.DocumentType.Income or Utility.DocumentType.AccountOpening => Permissions.VouchersPost,
        Utility.DocumentType.InstallmentPlan => Permissions.InstallmentsManage,
        Utility.DocumentType.InstallmentDiscount => Permissions.InstallmentsDiscount,
        Utility.DocumentType.AccountTransfer => Permissions.AccountTransferPost,
        _ => throw new ArgumentOutOfRangeException(nameof(t), t, "document type without a permission"),
    };

    public static IReadOnlyList<string> All =>
        Enum.GetValues<Utility.DocumentType>().Select(For).Distinct().ToList();
}

public static class RoleCodes
{
    public const string Admin = "admin";
    public const string Cashier = "cashier";
    public const string Storekeeper = "storekeeper";
    public const string Accountant = "accountant";

    public static readonly IReadOnlyList<string> All = [Admin, Cashier, Storekeeper, Accountant];

    /// <summary>Default grants seeded by the migration (admin has everything by code, not rows).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> DefaultGrants = new Dictionary<string, string[]>
    {
        [Cashier] = [Permissions.SalesPost, Permissions.ReceiptPost, Permissions.Print, Permissions.AccountTransferPost],
        [Storekeeper] = [Permissions.ProductsManage, Permissions.WarehousesManage, Permissions.StockPost, Permissions.Print],
        [Accountant] =
        [
            Permissions.ProductsManage, Permissions.AccountsManage, Permissions.ReceiptPost, Permissions.PurchasesPost,
            Permissions.VouchersPost, Permissions.InstallmentsManage, Permissions.ReportsView, Permissions.Print,
            Permissions.PostingCancel, Permissions.Export, Permissions.CostProfitView, Permissions.AccountTransferPost,
        ],
    };
}

public sealed class PermissionDeniedException(string permission)
    : Exception($"Permission denied: {permission}")
{
    public string Permission { get; } = permission;
}

/// <summary>Declares the permission a public data-service method requires.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequiresAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

/// <summary>The method needs one of these permissions, chosen by its input (e.g. the document type).
/// It first rejects a user holding none of them, then checks the specific one.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequiresAnyAttribute(params string[] permissions) : Attribute
{
    public IReadOnlyList<string> Permissions { get; } = permissions;
}

/// <summary>Marks a public data-service method that intentionally performs no permission check.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ExemptAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
