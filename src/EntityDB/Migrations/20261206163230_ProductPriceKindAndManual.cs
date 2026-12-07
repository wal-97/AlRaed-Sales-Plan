using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class ProductPriceKindAndManual : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProductPrices_ProductUnitId_PriceLevel_Currency",
                table: "ProductPrices");

            migrationBuilder.AddColumn<bool>(
                name: "IsManual",
                table: "ProductPrices",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "PriceKind",
                table: "ProductPrices",
                type: "int",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.CreateIndex(
                name: "IX_ProductPrices_ProductUnitId_PriceKind_PriceLevel_Currency",
                table: "ProductPrices",
                columns: new[] { "ProductUnitId", "PriceKind", "PriceLevel", "Currency" },
                unique: true);

            migrationBuilder.Sql("UPDATE [Products] SET [Kind] = 1 WHERE [Kind] = 2;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProductPrices_ProductUnitId_PriceKind_PriceLevel_Currency",
                table: "ProductPrices");

            migrationBuilder.DropColumn(
                name: "IsManual",
                table: "ProductPrices");

            migrationBuilder.DropColumn(
                name: "PriceKind",
                table: "ProductPrices");

            migrationBuilder.CreateIndex(
                name: "IX_ProductPrices_ProductUnitId_PriceLevel_Currency",
                table: "ProductPrices",
                columns: new[] { "ProductUnitId", "PriceLevel", "Currency" },
                unique: true);
        }
    }
}
