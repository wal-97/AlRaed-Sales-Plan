namespace Utility;

// Numeric values are persisted; never renumber.

public enum Currency { IQD = 1, USD = 2 }

public enum PriceLevel { Retail = 1, Wholesale = 2, Installment = 3 }

public enum ProductPriceKind { Purchase = 1, Sale = 2 }

public enum ProductKind { Standard = 1, Packaged = 2, Service = 3 }

public enum ProductCostMethod { MovingAverage = 1, LastPurchase = 2 }

public enum WarehouseKind { Sellable = 1, Damaged = 2 }

public enum AccountKind { Customer = 1, Supplier = 2, CashBox = 3, Expense = 4, System = 5 }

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
