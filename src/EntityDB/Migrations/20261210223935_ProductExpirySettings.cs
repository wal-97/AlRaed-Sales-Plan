using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class ProductExpirySettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ExpiryAlertDays",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ExpiryBatchType",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<int>(
                name: "ExpiryDateFormat",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<bool>(
                name: "ExpiryEnabled",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ExpiryMode",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "ExpiryWithdrawalMethod",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateOnly>(
                name: "SingleExpiryDate",
                table: "Products",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProductExpiryBatches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    BatchNo = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    ExpiryDate = table.Column<DateOnly>(type: "date", nullable: true),
                    AllocatedQuantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductExpiryBatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductExpiryBatches_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductExpiryBatches_ProductId_BatchNo",
                table: "ProductExpiryBatches",
                columns: new[] { "ProductId", "BatchNo" },
                unique: true,
                filter: "[BatchNo] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductExpiryBatches");

            migrationBuilder.DropColumn(
                name: "ExpiryAlertDays",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ExpiryBatchType",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ExpiryDateFormat",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ExpiryEnabled",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ExpiryMode",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ExpiryWithdrawalMethod",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "SingleExpiryDate",
                table: "Products");
        }
    }
}
