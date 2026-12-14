namespace Domain.Models;

/// <summary>Stable codes of seeded records. Code refers to seeded rows by these, never by Id.</summary>
public static class SystemAccounts
{
    public const string Inventory = "inventory";
    public const string Sales = "sales";
    public const string CostOfSales = "cost_of_sales";
    public const string DamageLoss = "damage_loss";
    public const string StockVariance = "stock_variance";
    public const string InstallmentDiscount = "installment_discount";
    public const string OpeningBalances = "opening_balances";
    public const string CashCustomer = "cash_customer";
    /// <summary>Bridges entries whose sides are in different currencies, so every entry balances per currency.</summary>
    public const string CurrencyPosition = "currency_position";
    /// <summary>The main cash box: an ordinary cash box (not IsSystem) that is seeded and cannot be deleted.</summary>
    public const string MainCashBox = "main_cash_box";
}

public static class SystemWarehouses
{
    public const string Main = "main";
    public const string Damaged = "damaged";
}
