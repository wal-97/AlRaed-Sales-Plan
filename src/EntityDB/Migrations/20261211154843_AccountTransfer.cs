using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class AccountTransfer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TargetAccountId",
                table: "Documents",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "UsdAmount",
                table: "Documents",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_Documents_TargetAccountId",
                table: "Documents",
                column: "TargetAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_Documents_Accounts_TargetAccountId",
                table: "Documents",
                column: "TargetAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Seed (frozen literals): the number sequence of DocumentType.AccountTransfer (18), and the new
            // Vouchers.Transfer permission for the accountant and the cashier (the admin holds every key in code).
            migrationBuilder.Sql(
                "INSERT INTO Sequences (DocumentType, [Next]) VALUES (18, 1);\n"
                + "INSERT INTO RolePermissions (RoleId, PermissionKey) SELECT Id, N'Vouchers.Transfer' FROM Roles "
                + "WHERE SystemCode IN (N'accountant', N'cashier');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DELETE FROM RolePermissions WHERE PermissionKey = N'Vouchers.Transfer';\n"
                + "DELETE FROM Sequences WHERE DocumentType = 18;");

            migrationBuilder.DropForeignKey(
                name: "FK_Documents_Accounts_TargetAccountId",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_Documents_TargetAccountId",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "TargetAccountId",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "UsdAmount",
                table: "Documents");
        }
    }
}
