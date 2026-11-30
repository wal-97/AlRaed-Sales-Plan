using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EntityDB.Migrations
{
    /// <inheritdoc />
    public partial class InstallmentDetailsAndDownPayment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "DownPayment",
                table: "Plans",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "DownPaymentVoucherId",
                table: "Plans",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GuarantorAddress",
                table: "Plans",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GuarantorPhone",
                table: "Plans",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Plans_DownPaymentVoucherId",
                table: "Plans",
                column: "DownPaymentVoucherId");

            migrationBuilder.AddForeignKey(
                name: "FK_Plans_Documents_DownPaymentVoucherId",
                table: "Plans",
                column: "DownPaymentVoucherId",
                principalTable: "Documents",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Plans_Documents_DownPaymentVoucherId",
                table: "Plans");

            migrationBuilder.DropIndex(
                name: "IX_Plans_DownPaymentVoucherId",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "DownPayment",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "DownPaymentVoucherId",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "GuarantorAddress",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "GuarantorPhone",
                table: "Plans");
        }
    }
}
