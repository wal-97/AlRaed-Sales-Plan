namespace Utility;

// Numeric values are persisted; never renumber.

public enum Currency { IQD = 1, USD = 2 }

/// <summary>How this machine reaches its database: a SQL Server instance by name, or LocalDB on this machine only.</summary>
public enum DbConnectionMode { SqlServer = 1, LocalDb = 2 }

public enum PriceLevel { Retail = 1, Wholesale = 2, Installment = 3 }

public enum ProductPriceKind { Purchase = 1, Sale = 2 }

public enum ProductKind { Standard = 1, Packaged = 2, Service = 3 }

public enum ProductCostMethod { MovingAverage = 1, LastPurchase = 2 }

public enum ExpiryMode { Single = 1, Multiple = 2 }

public enum ExpiryBatchType { ExpiryDateOnly = 1, BatchNumberOnly = 2, ExpiryAndBatchNumber = 3 }

public enum ExpiryDateFormat { YearMonthDay = 1, YearMonth = 2, Year = 3 }

public enum ExpiryWithdrawalMethod { ManualSelection = 1, EarliestExpiry = 2, OldestAdded = 3 }

public enum WarehouseKind { Sellable = 1, Damaged = 2 }

/// <summary>The paper this device prints on.</summary>
public enum PaperSize { A4 = 1, Receipt80 = 2 }

/// <summary>What an audit entry records; the log stores the name, and an unknown name reads as Other.</summary>
public enum AuditAction { Other = 0, Post = 1, Reverse = 2, PriceChange = 3, PlanCreate = 4, Create = 5, Update = 6, Delete = 7, DeleteDraft = 8 }

/// <summary>The kind of record an audit entry is about (definitions, or a deleted draft document).</summary>
public enum AuditEntity
{
    None = 0, Product = 1, ProductUnit = 2, ProductPrice = 3, ProductGroup = 4, Company = 5, Warehouse = 6, Account = 7,
    User = 8, Role = 9, ExchangeRate = 10, StoreProfile = 11, Document = 12,
}

/// <summary>Why a product shows in the stock alerts report (from the alert settings of its card).</summary>
public enum StockAlertKind { BelowMinimum = 1, BelowSafety = 2, AboveMaximum = 3, Stagnant = 4, BelowSalesTarget = 5, ExpiringSoon = 6, Expired = 7 }

/// <summary>Revenue: income other than sales (rent received, commissions), taken in by an income voucher.</summary>
public enum AccountKind { Customer = 1, Supplier = 2, CashBox = 3, Expense = 4, System = 5, Revenue = 6 }

/// <summary>Document types that own a number sequence. Reversal is a status/link, not a type.</summary>
public enum DocumentType
{
    OpeningStock = 1,
    Purchase = 2,
    PurchaseReturn = 3,
    Sale = 4,
    SaleReturn = 5,
    Quotation = 6,
    StockIn = 7,
    StockOut = 8,
    Transfer = 9,
    Damage = 10,
    StockAdjustment = 11,
    Receipt = 12,
    Payment = 13,
    Expense = 14,
    InstallmentPlan = 15,
    InstallmentDiscount = 16,
    AccountOpening = 17,
    /// <summary>Moves money from one account to another (cash box to cash box included), dinar and dollar together.</summary>
    AccountTransfer = 18,
    /// <summary>Money taken into a cash box from a revenue account (income other than sales); the opposite of an expense.</summary>
    Income = 19,
}

public enum ResultCode
{
    Ok = 0,
    NotFound = 1,
    Invalid = 2,
    Duplicate = 3,
    InUse = 4,
    Rejected = 5,
    Conflict = 6,
    Failed = 7,
}
