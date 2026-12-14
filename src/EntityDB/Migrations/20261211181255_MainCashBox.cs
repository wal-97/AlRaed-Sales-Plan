using Domain.Models;
using Microsoft.EntityFrameworkCore.Migrations;
using Utility;
using Utility.Properties.Langs;

#nullable disable

namespace EntityDB.Migrations
{
    /// <summary>
    /// Seeds the main cash box, a normal (non-system) cash box with SystemCode main_cash_box, so every
    /// database has a box to fund and to print a statement for. A box already named like it is adopted.
    /// </summary>
    public partial class MainCashBox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var name = "N'" + Lang.SysAcc_MainCashBox.Replace("'", "''") + "'";
            var kind = (int)AccountKind.CashBox;
            var code = "N'" + SystemAccounts.MainCashBox + "'";
            migrationBuilder.Sql(
                $"IF EXISTS (SELECT 1 FROM Accounts WHERE Kind = {kind} AND Name = {name})\n"
                + $"    UPDATE Accounts SET SystemCode = {code} WHERE Kind = {kind} AND Name = {name};\n"
                + "ELSE\n"
                + $"    INSERT INTO Accounts (Name, Kind, IsSystem, SystemCode, IsActive) VALUES ({name}, {kind}, 0, {code}, 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The box may carry documents by now, so it is kept and only loses its code.
            migrationBuilder.Sql("UPDATE Accounts SET SystemCode = NULL WHERE SystemCode = N'main_cash_box';");
        }
    }
}
