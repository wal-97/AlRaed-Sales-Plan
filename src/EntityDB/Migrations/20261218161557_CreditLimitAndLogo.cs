using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class CreditLimitAndLogo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "Logo",
                table: "StoreProfiles",
                type: "varbinary(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CreditLimit",
                table: "Accounts",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Accounts_CreditLimit",
                table: "Accounts",
                sql: "[CreditLimit] IS NULL OR [CreditLimit] >= 0");

            // The income voucher (document type 19) numbers its own documents; it is granted with the other vouchers
            // (Vouchers.Post), so no permission rows are needed.
            migrationBuilder.Sql("INSERT INTO Sequences (DocumentType, [Next]) VALUES (19, 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM Sequences WHERE DocumentType = 19;");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Accounts_CreditLimit",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "Logo",
                table: "StoreProfiles");

            migrationBuilder.DropColumn(
                name: "CreditLimit",
                table: "Accounts");
        }
    }
}
