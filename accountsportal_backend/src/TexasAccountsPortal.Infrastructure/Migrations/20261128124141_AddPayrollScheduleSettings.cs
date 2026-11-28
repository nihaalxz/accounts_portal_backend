using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TexasAccountsPortal.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPayrollScheduleSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "payroll_settings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AutoAccrualEnabled = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    UseLastDayOfMonth = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    AccrualDayOfMonth = table.Column<int>(type: "int", nullable: false, defaultValue: 31),
                    AccrualHourAst = table.Column<int>(type: "int", nullable: false, defaultValue: 23),
                    UpdatedBy = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payroll_settings", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payroll_settings");
        }
    }
}
