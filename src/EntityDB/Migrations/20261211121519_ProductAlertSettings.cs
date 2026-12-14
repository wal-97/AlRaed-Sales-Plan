using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class ProductAlertSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MaximumQuantityAlertEnabled",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "MaximumQuantityAlertValue",
                table: "Products",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "MinimumQuantityAlertEnabled",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "MinimumQuantityAlertValue",
                table: "Products",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "MonthlySalesTargetEnabled",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "MonthlySalesTargetValue",
                table: "Products",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "SafetyStockAlertEnabled",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "SafetyStockAlertValue",
                table: "Products",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "StagnationAlertDays",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "StagnationAlertEnabled",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_AlertSettings",
                table: "Products",
                sql: "[MinimumQuantityAlertValue] >= 0 AND [MaximumQuantityAlertValue] >= 0 AND [SafetyStockAlertValue] >= 0 AND [StagnationAlertDays] >= 0 AND [MonthlySalesTargetValue] >= 0 AND ([MinimumQuantityAlertEnabled] = 0 OR [MaximumQuantityAlertEnabled] = 0 OR [MaximumQuantityAlertValue] > [MinimumQuantityAlertValue]) AND ([MinimumQuantityAlertEnabled] = 0 OR [SafetyStockAlertEnabled] = 0 OR [SafetyStockAlertValue] <= [MinimumQuantityAlertValue])");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_AlertSettings",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "MaximumQuantityAlertEnabled",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "MaximumQuantityAlertValue",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "MinimumQuantityAlertEnabled",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "MinimumQuantityAlertValue",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "MonthlySalesTargetEnabled",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "MonthlySalesTargetValue",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "SafetyStockAlertEnabled",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "SafetyStockAlertValue",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "StagnationAlertDays",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "StagnationAlertEnabled",
                table: "Products");
        }
    }
}
