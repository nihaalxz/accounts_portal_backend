using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasAccountsPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStaffSalaryWalletAndLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "staff_salary_profiles",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<decimal>(
                name: "Wallet",
                table: "staff_salary_profiles",
                type: "decimal(19,3)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "PayoutType",
                table: "salary_payments",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "SalaryPayout");

            migrationBuilder.CreateTable(
                name: "staff_wallet_transactions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SalaryProfileId = table.Column<long>(type: "bigint", nullable: false),
                    TransactionType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    BalanceBefore = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    BalanceAfter = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    PayrollMonth = table.Column<int>(type: "int", nullable: true),
                    PayrollYear = table.Column<int>(type: "int", nullable: true),
                    SalaryPaymentId = table.Column<long>(type: "bigint", nullable: true),
                    FinancialTransactionId = table.Column<long>(type: "bigint", nullable: true),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Remarks = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_staff_wallet_transactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_staff_wallet_transactions_staff_salary_profiles_SalaryProfileId",
                        column: x => x.SalaryProfileId,
                        principalTable: "staff_salary_profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_staff_wallet_transactions_SalaryPaymentId",
                table: "staff_wallet_transactions",
                column: "SalaryPaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_staff_wallet_transactions_SalaryProfileId_CreatedAt",
                table: "staff_wallet_transactions",
                columns: new[] { "SalaryProfileId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_staff_wallet_transactions_SalaryProfileId_PayrollYear_PayrollMonth",
                table: "staff_wallet_transactions",
                columns: new[] { "SalaryProfileId", "PayrollYear", "PayrollMonth" },
                unique: true,
                filter: "[TransactionType] = 'MonthlyAccrual' AND [PayrollYear] IS NOT NULL AND [PayrollMonth] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "staff_wallet_transactions");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "staff_salary_profiles");

            migrationBuilder.DropColumn(
                name: "Wallet",
                table: "staff_salary_profiles");

            migrationBuilder.DropColumn(
                name: "PayoutType",
                table: "salary_payments");
        }
    }
}
