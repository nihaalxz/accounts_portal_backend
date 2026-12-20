using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasAccountsPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOutstandingPayables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "outstanding_payable_adjustments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExpenseHeaderId = table.Column<long>(type: "bigint", nullable: false),
                    AdjustmentType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    PreviousDueAmount = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    NewDueAmount = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    DeltaAmount = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outstanding_payable_adjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_outstanding_payable_adjustments_payment_categories_ExpenseHeaderId",
                        column: x => x.ExpenseHeaderId,
                        principalTable: "payment_categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "outstanding_payable_profiles",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExpenseHeaderId = table.Column<long>(type: "bigint", nullable: false),
                    PayableType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    TotalDueAmount = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    OpeningPaidAmount = table.Column<decimal>(type: "decimal(19,3)", nullable: false),
                    InstallmentAmount = table.Column<decimal>(type: "decimal(19,3)", nullable: true),
                    NextDueDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Frequency = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    IsPaused = table.Column<bool>(type: "bit", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedBy = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outstanding_payable_profiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_outstanding_payable_profiles_payment_categories_ExpenseHeaderId",
                        column: x => x.ExpenseHeaderId,
                        principalTable: "payment_categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_outstanding_payable_adjustments_ExpenseHeaderId_CreatedAt",
                table: "outstanding_payable_adjustments",
                columns: new[] { "ExpenseHeaderId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_outstanding_payable_profiles_ExpenseHeaderId",
                table: "outstanding_payable_profiles",
                column: "ExpenseHeaderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_outstanding_payable_profiles_NextDueDate",
                table: "outstanding_payable_profiles",
                column: "NextDueDate");

            migrationBuilder.CreateIndex(
                name: "IX_outstanding_payable_profiles_PayableType",
                table: "outstanding_payable_profiles",
                column: "PayableType");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outstanding_payable_adjustments");

            migrationBuilder.DropTable(
                name: "outstanding_payable_profiles");
        }
    }
}
