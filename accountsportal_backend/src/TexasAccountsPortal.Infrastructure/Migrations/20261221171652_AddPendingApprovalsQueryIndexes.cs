using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasAccountsPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPendingApprovalsQueryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_transactions_Status_TransactionType_CreatedAt",
                table: "transactions",
                columns: new[] { "Status", "TransactionType", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_supplier_payments_Status_ExternalReference_CreatedAt",
                table: "supplier_payments",
                columns: new[] { "Status", "ExternalReference", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sales_returns_Status_CreatedAt",
                table: "sales_returns",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_salary_payments_Status_CreatedAt",
                table: "salary_payments",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_purchase_returns_Status_CreatedAt",
                table: "purchase_returns",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_pending_approvals_Status_SubmittedAt",
                table: "pending_approvals",
                columns: new[] { "Status", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_payments_Status_CreatedAt",
                table: "payments",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_journals_Status_CreatedAt",
                table: "journals",
                columns: new[] { "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transactions_Status_TransactionType_CreatedAt",
                table: "transactions");

            migrationBuilder.DropIndex(
                name: "IX_supplier_payments_Status_ExternalReference_CreatedAt",
                table: "supplier_payments");

            migrationBuilder.DropIndex(
                name: "IX_sales_returns_Status_CreatedAt",
                table: "sales_returns");

            migrationBuilder.DropIndex(
                name: "IX_salary_payments_Status_CreatedAt",
                table: "salary_payments");

            migrationBuilder.DropIndex(
                name: "IX_purchase_returns_Status_CreatedAt",
                table: "purchase_returns");

            migrationBuilder.DropIndex(
                name: "IX_pending_approvals_Status_SubmittedAt",
                table: "pending_approvals");

            migrationBuilder.DropIndex(
                name: "IX_payments_Status_CreatedAt",
                table: "payments");

            migrationBuilder.DropIndex(
                name: "IX_journals_Status_CreatedAt",
                table: "journals");
        }
    }
}
