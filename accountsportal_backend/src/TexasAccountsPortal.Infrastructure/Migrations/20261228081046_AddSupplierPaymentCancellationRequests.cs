using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasAccountsPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSupplierPaymentCancellationRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CancellationReason",
                table: "supplier_payments",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "supplier_payments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CancelledByUserId",
                table: "supplier_payments",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "supplier_payment_cancellation_requests",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentNumber = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    SupplierPaymentId = table.Column<long>(type: "bigint", nullable: false),
                    SupplierPaymentDocumentNumber = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    SupplierId = table.Column<long>(type: "bigint", nullable: false),
                    SupplierName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    ServiceType = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    ExternalReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    BookingDocumentNumber = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    PaymentMethod = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    RequestedByUserId = table.Column<long>(type: "bigint", nullable: false),
                    RequestedByName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReviewedByUserId = table.Column<long>(type: "bigint", nullable: true),
                    ReviewedByName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReviewNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_supplier_payment_cancellation_requests", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_supplier_payment_cancellation_requests_DocumentNumber",
                table: "supplier_payment_cancellation_requests",
                column: "DocumentNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_supplier_payment_cancellation_requests_ServiceType_ExternalReference",
                table: "supplier_payment_cancellation_requests",
                columns: new[] { "ServiceType", "ExternalReference" });

            migrationBuilder.CreateIndex(
                name: "IX_supplier_payment_cancellation_requests_Status_RequestedAt",
                table: "supplier_payment_cancellation_requests",
                columns: new[] { "Status", "RequestedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_supplier_payment_cancellation_requests_SupplierPaymentId_Status",
                table: "supplier_payment_cancellation_requests",
                columns: new[] { "SupplierPaymentId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "supplier_payment_cancellation_requests");

            migrationBuilder.DropColumn(
                name: "CancellationReason",
                table: "supplier_payments");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "supplier_payments");

            migrationBuilder.DropColumn(
                name: "CancelledByUserId",
                table: "supplier_payments");
        }
    }
}
