using System.Windows.Controls;
using AlRaedSales.UI.Pages.Accounts;
using AlRaedSales.UI.Pages.Admin;
using AlRaedSales.UI.Pages.Documents;
using AlRaedSales.UI.Pages.General;
using AlRaedSales.UI.Pages.Installments;
using AlRaedSales.UI.Pages.Reports;
using AlRaedSales.UI.Pages.Stock;
using Domain.Security;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

/// <summary>A screen in the menu. <see cref="Create"/> null = not built yet ("soon", shown disabled).</summary>
public sealed record NavItem(string Key, string Title, string? Permission, Func<UserControl>? Create, string SectionKey = "")
{
    public bool IsReady => Create is not null;
}

/// <summary>A main menu button. A leaf section (Home) opens its single item directly.</summary>
public sealed record NavSection(string Key, string Title, string Icon, string AccentKey, IReadOnlyList<NavItem> Items, bool IsLeaf = false);

/// <summary>
/// Main menu in Al-Raed order (design system §1.2): main buttons that open their sub-buttons underneath.
/// Every entry carries its permission, so nobody sees a section they may never use. Services still enforce it.
/// </summary>
public static class SM
{
    public static readonly NavItem Home = new("home", Lang.Nav_Home, null, () => new PageHome(), "home");
    public static readonly NavItem QuickAccess = new("quick-access", Lang.QuickAccess_Title, null, () => new PageQuickAccess(), "home");

    private static Func<UserControl> Doc(DocumentType t, bool cashier = false) => () => new PageDocument(t, cashier);
    private static Func<UserControl> Voucher(DocumentType t) => () => new PageVoucher(t);

    public static IReadOnlyList<NavSection> Sections() =>
    [
        new("home", Lang.Nav_Home, "home", "Primary", [Home], IsLeaf: true),
        Section("stock", Lang.Sec_Stock, "box", "Section.Stock",
        [
            new("products", Lang.Nav_Products, Permissions.ProductsManage, () => new PageProducts()),
            new("groups", Lang.Nav_Groups, Permissions.ProductsManage, () => new PageGroups()),
            new("companies", Lang.Nav_Companies, Permissions.ProductsManage, () => new PageCompanies()),
            new("warehouses", Lang.Nav_Warehouses, Permissions.WarehousesManage, () => new PageWarehouses()),
            new("stock-in", Lang.Nav_StockIn, Permissions.StockPost, Doc(DocumentType.StockIn)),
            new("stock-out", Lang.Nav_StockOut, Permissions.StockPost, Doc(DocumentType.StockOut)),
            new("transfer", Lang.Nav_Transfer, Permissions.StockPost, Doc(DocumentType.Transfer)),
            new("damage", Lang.Nav_Damage, Permissions.StockPost, Doc(DocumentType.Damage)),
            new("adjustment", Lang.Nav_Adjustment, Permissions.StockPost, Doc(DocumentType.StockAdjustment)),
            new("stock-count", Lang.Nav_StockCount, Permissions.StockPost, () => new PageStockCount()),
            new("opening-stock", Lang.Nav_OpeningStock, Permissions.StockPost, Doc(DocumentType.OpeningStock)),
            new("stock-log", Lang.Nav_StockLog, Permissions.ReportsView, () => new PageReports("stock-log")),
        ]),
        Section("sales", Lang.Sec_Sales, "cart", "Section.Sales",
        [
            new("sale", Lang.Nav_Sale, Permissions.SalesPost, Doc(DocumentType.Sale)),
            new("cashier", Lang.Nav_Cashier, Permissions.SalesPost, Doc(DocumentType.Sale, cashier: true)),
            new("sale-return", Lang.Nav_SaleReturn, Permissions.SalesPost, Doc(DocumentType.SaleReturn)),
            new("quotation", Lang.Nav_Quotation, Permissions.SalesPost, Doc(DocumentType.Quotation)),
            new("sales-log", Lang.Nav_PreviousLists, Permissions.ReportsView, () => new PageReports("sales-log")),
        ]),
        Section("purchases", Lang.Sec_Purchases, "truck", "Section.Purchases",
        [
            new("purchase", Lang.Nav_Purchase, Permissions.PurchasesPost, Doc(DocumentType.Purchase)),
            new("purchase-return", Lang.Nav_PurchaseReturn, Permissions.PurchasesPost, Doc(DocumentType.PurchaseReturn)),
            new("purchases-log", Lang.Nav_PreviousLists, Permissions.ReportsView, () => new PageReports("purchases-log")),
        ]),
        Section("installments", Lang.Sec_Installments, "calendar", "Section.Installments",
        [
            new("plan", Lang.Nav_PlanNew, Permissions.InstallmentsManage, () => new PageInstallments()),
            new("plan-pay", Lang.Nav_PlanPay, Permissions.ReceiptPost, Voucher(DocumentType.Receipt)),
            new("plan-due", Lang.Nav_PlanDue, Permissions.InstallmentsManage, () => new PageInstallments(dueMode: true)),
        ]),
        Section("vouchers", Lang.Sec_Vouchers, "receipt", "Section.Vouchers",
        [
            new("receipt", Lang.Nav_Receipt, Permissions.ReceiptPost, Voucher(DocumentType.Receipt)),
            new("payment", Lang.Nav_Payment, Permissions.VouchersPost, Voucher(DocumentType.Payment)),
            new("expense", Lang.Nav_Expense, Permissions.VouchersPost, Voucher(DocumentType.Expense)),
            new("income", Lang.Nav_Income, Permissions.VouchersPost, Voucher(DocumentType.Income)),
            new("account-opening", Lang.Nav_AccountOpening, Permissions.VouchersPost, Voucher(DocumentType.AccountOpening)),
            new("account-transfer", Lang.Nav_AccountTransfer, Permissions.AccountTransferPost, Voucher(DocumentType.AccountTransfer)),
            new("vouchers-log", Lang.Nav_VouchersLog, Permissions.ReportsView, () => new PageReports("vouchers-log")),
        ]),
        Section("accounts", Lang.Sec_Accounts, "wallet", "Section.Accounts",
        [
            new("customers", Lang.Nav_Customers, Permissions.AccountsManage, () => new PageAccounts(AccountKind.Customer)),
            new("suppliers", Lang.Nav_Suppliers, Permissions.AccountsManage, () => new PageAccounts(AccountKind.Supplier)),
            new("cashboxes", Lang.Nav_CashBoxes, Permissions.AccountsManage, () => new PageAccounts(AccountKind.CashBox)),
            new("expenses", Lang.Nav_Expenses, Permissions.AccountsManage, () => new PageAccounts(AccountKind.Expense)),
            new("revenues", Lang.Nav_Revenues, Permissions.AccountsManage, () => new PageAccounts(AccountKind.Revenue)),
            new("system-accounts", Lang.Nav_SystemAccounts, Permissions.AccountsManage, () => new PageAccounts(AccountKind.System)),
            new("cashbox-balances", Lang.Nav_CashBoxBalances, Permissions.ReportsView, () => new PageCashBoxBalances()),
            new("statement", Lang.Nav_Statement, Permissions.ReportsView, () => new PageReports("accounts")),
        ]),
        Section("reports", Lang.Sec_Reports, "chart", "Section.Reports",
        [
            new("rep-lists", Lang.Nav_RepLists, Permissions.ReportsView, () => new PageReports("lists")),
            new("rep-sales", Lang.Nav_RepSales, Permissions.ReportsView, () => new PageReports("sales")),
            new("rep-profit", Lang.Nav_RepProfit, Permissions.CostProfitView, () => new PageReports("profit")),
            new("rep-stock", Lang.Nav_RepStock, Permissions.ReportsView, () => new PageReports("stock")),
            new("rep-accounts", Lang.Nav_RepAccounts, Permissions.ReportsView, () => new PageReports("accounts")),
            new("rep-installments", Lang.Nav_RepInstallments, Permissions.InstallmentsManage, () => new PageReports("installments")),
        ]),
        Section("admin", Lang.Sec_Admin, "shield", "Section.Admin",
        [
            new("users", Lang.Nav_Users, Permissions.UsersManage, () => new PageUsers()),
            new("roles", Lang.Nav_Roles, Permissions.UsersManage, () => new PageRoles()),
            new("rates", Lang.Nav_ExchangeRates, Permissions.SettingsManage, () => new PageExchangeRates()),
            new("settings", Lang.Nav_Settings, null, () => new PageSettings()),
            new("audit", Lang.Nav_Audit, Permissions.UsersManage, () => new PageReports("audit")),
#if DEBUG
            // The component gallery is a design reference: shown to whoever manages the settings, not to every user.
            new("gallery", Lang.Nav_Gallery, Permissions.SettingsManage, () => new PageGallery()),
#endif
        ]),
    ];

    private static NavSection Section(string key, string title, string icon, string accent, IReadOnlyList<NavItem> items) =>
        new(key, title, icon, accent, items.Select(i => i with { SectionKey = key }).ToList());

    /// <summary>Sections and items the signed-in user may see (sections with nothing visible are dropped).</summary>
    public static IReadOnlyList<NavSection> Visible(Func<string, bool> has) =>
        Sections()
            .Select(s => s with { Items = s.Items.Where(i => i.Permission is null || has(i.Permission)).ToList() })
            .Where(s => s.Items.Count > 0)
            .ToList();

    public static NavItem? Find(string key) => Sections().SelectMany(s => s.Items).FirstOrDefault(i => i.Key == key);

    /// <summary>The menu entry that opens documents of a type.</summary>
    public static string KeyFor(DocumentType t) => t switch
    {
        DocumentType.Sale => "sale",
        DocumentType.SaleReturn => "sale-return",
        DocumentType.Quotation => "quotation",
        DocumentType.Purchase => "purchase",
        DocumentType.PurchaseReturn => "purchase-return",
        DocumentType.StockIn => "stock-in",
        DocumentType.StockOut => "stock-out",
        DocumentType.Transfer => "transfer",
        DocumentType.Damage => "damage",
        DocumentType.StockAdjustment => "adjustment",
        DocumentType.OpeningStock => "opening-stock",
        DocumentType.Receipt => "receipt",
        DocumentType.Payment => "payment",
        DocumentType.Expense => "expense",
        DocumentType.Income => "income",
        DocumentType.AccountOpening => "account-opening",
        DocumentType.AccountTransfer => "account-transfer",
        _ => "home",
    };

    public static string RoleName(string? code) => code switch
    {
        RoleCodes.Admin => Lang.Role_Admin,
        RoleCodes.Cashier => Lang.Role_Cashier,
        RoleCodes.Storekeeper => Lang.Role_Storekeeper,
        RoleCodes.Accountant => Lang.Role_Accountant,
        _ => "",
    };
}
