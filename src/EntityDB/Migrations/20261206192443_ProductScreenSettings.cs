using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class ProductScreenSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CostMethod",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "SaleCurrency",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.Sql("""
                UPDATE p
                SET [SaleCurrency] = COALESCE((
                    SELECT TOP (1) price.[Currency]
                    FROM [ProductUnits] unit
                    INNER JOIN [ProductPrices] price ON price.[ProductUnitId] = unit.[Id]
                    WHERE unit.[ProductId] = p.[Id]
                      AND unit.[IsBase] = 1
                      AND price.[PriceKind] = 2
                      AND price.[PriceLevel] = 1
                    ORDER BY CASE WHEN price.[Currency] = p.[CostCurrency] THEN 0 ELSE 1 END
                ), p.[CostCurrency])
                FROM [Products] AS p;
                """);

            migrationBuilder.CreateTable(
                name: "ProductUnitNames",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductUnitNames", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductUnitNames_Name",
                table: "ProductUnitNames",
                column: "Name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductUnitNames");

            migrationBuilder.DropColumn(
                name: "CostMethod",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "SaleCurrency",
                table: "Products");
        }
    }
}
