using System.Text;
using Domain.Models;
using Domain.Security;
using Microsoft.EntityFrameworkCore.Migrations;
using Utility;
using Utility.Properties.Langs;

namespace EntityDB.Migrations.Seed;

/// <summary>
/// Seed data of the Initial migration. It runs exactly once, as part of that migration, so it never
/// re-grants a permission an administrator removed later. Frozen: later seed changes go in new migrations.
/// </summary>
internal static class InitialSeed
{
    public static void Up(MigrationBuilder mb)
    {
        var sql = new StringBuilder();

        // Roles and their default grants (admin gets everything in code, not rows).
        (string Code, string Name)[] roles =
        [
            (RoleCodes.Admin, Lang.Role_Admin), (RoleCodes.Cashier, Lang.Role_Cashier),
            (RoleCodes.Storekeeper, Lang.Role_Storekeeper), (RoleCodes.Accountant, Lang.Role_Accountant),
        ];
        foreach (var (code, name) in roles)
            sql.AppendLine($"INSERT INTO Roles (Name, SystemCode) VALUES ({S(name)}, {S(code)});");
        // Frozen literals. This migration must insert the same rows forever, so it must not read live
        // collections (RoleCodes.DefaultGrants, Enum.GetValues): a permission key or document type added
        // later is inserted by its own migration, and would otherwise be inserted twice on a new database.
        (string Code, string[] Keys)[] grants =
        [
            ("cashier", new[] { "Sales.Post", "Receipt.Post", "Print" }),
            ("storekeeper", new[] { "Products.Manage", "Warehouses.Manage", "Stock.Post", "Print" }),
            ("accountant", new[]
            {
                "Products.Manage", "Accounts.Manage", "Receipt.Post", "Purchases.Post", "Vouchers.Post",
                "Installments.Manage", "Reports.View", "Print", "Posting.Cancel", "Export", "CostProfit.View",
            }),
        ];
        foreach (var (code, keys) in grants)
            foreach (var key in keys)
                sql.AppendLine($"INSERT INTO RolePermissions (RoleId, PermissionKey) SELECT Id, {S(key)} FROM Roles WHERE SystemCode = {S(code)};");

        // Warehouses: one sellable default, one for damaged goods.
        sql.AppendLine($"INSERT INTO Warehouses (Name, Kind, IsDefault, IsActive, SystemCode) VALUES ({S(Lang.Wh_Main)}, {(int)WarehouseKind.Sellable}, 1, 1, {S(SystemWarehouses.Main)});");
        sql.AppendLine($"INSERT INTO Warehouses (Name, Kind, IsDefault, IsActive, SystemCode) VALUES ({S(Lang.Wh_Damaged)}, {(int)WarehouseKind.Damaged}, 0, 1, {S(SystemWarehouses.Damaged)});");

        // System posting accounts (03-data model).
        (string Code, string Name, AccountKind Kind)[] accounts =
        [
            (SystemAccounts.Inventory, Lang.SysAcc_Inventory, AccountKind.System),
            (SystemAccounts.Sales, Lang.SysAcc_Sales, AccountKind.System),
            (SystemAccounts.CostOfSales, Lang.SysAcc_CostOfSales, AccountKind.System),
            (SystemAccounts.DamageLoss, Lang.SysAcc_DamageLoss, AccountKind.System),
            (SystemAccounts.StockVariance, Lang.SysAcc_StockVariance, AccountKind.System),
            (SystemAccounts.InstallmentDiscount, Lang.SysAcc_InstallmentDiscount, AccountKind.System),
            (SystemAccounts.OpeningBalances, Lang.SysAcc_OpeningBalances, AccountKind.System),
            (SystemAccounts.CashCustomer, Lang.SysAcc_CashCustomer, AccountKind.Customer),
        ];
        foreach (var (code, name, kind) in accounts)
            sql.AppendLine($"INSERT INTO Accounts (Name, Kind, IsSystem, SystemCode, IsActive) VALUES ({S(name)}, {(int)kind}, 1, {S(code)}, 1);");

        // One number sequence per document type known to this migration (DocumentType 1..17, frozen).
        const int lastDocumentType = 17;
        for (var t = 1; t <= lastDocumentType; t++)
            sql.AppendLine($"INSERT INTO Sequences (DocumentType, [Next]) VALUES ({t}, 1);");

        mb.Sql(sql.ToString());
    }

    private static string S(string value) => "N'" + value.Replace("'", "''") + "'";
}
