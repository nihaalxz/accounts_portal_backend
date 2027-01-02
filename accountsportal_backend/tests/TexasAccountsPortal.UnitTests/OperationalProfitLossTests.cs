using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Reporting;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class OperationalProfitLossTests
    {
        [Fact]
        public async Task OperationalProfitAndLoss_ExcludesSalaryPayoutFromOverhead_AndAvoidsDoubleCounting()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: $"PnlTestDb_{Guid.NewGuid()}")
                .Options;

            using var context = new AccountsDbContext(dbOptions);
            var salesPortalClient = new FakeSalesPortalClient();
            var reportingService = new ReportingService(context, salesPortalClient);

            // 1. Seed Expense Headers
            var rentHeader = new ExpenseHeader { Name = "Office Rent", Category = "Expenses" };
            var salaryHeader = new ExpenseHeader { Name = "Staff Salary", Category = "Expenses" };
            context.ExpenseHeaders.AddRange(rentHeader, salaryHeader);
            await context.SaveChangesAsync();

            // 2. Normal approved overhead expense (100 BHD rent)
            var rentExp = Expense.Create(
                expenseNumber: "EXP-RENT-01",
                expenseCategoryId: rentHeader.Id,
                amount: 100m,
                description: "Office rent",
                paymentMethod: PaymentMethod.Bank,
                expenseDate: new DateTime(2026, 11, 14),
                correlationId: "corr-rent-01",
                createdBy: 1L
            );
            rentExp.Submit();
            rentExp.Approve(1L, 0);

            // 3. Mirrored salary payout expense (100 BHD salary payout)
            var salaryExp = Expense.Create(
                expenseNumber: "EXP-SAL-01",
                expenseCategoryId: salaryHeader.Id,
                amount: 100m,
                description: "Salary payout to Employee",
                paymentMethod: PaymentMethod.Cash,
                expenseDate: new DateTime(2026, 11, 14),
                correlationId: "SalaryPayout_1",
                createdBy: 1L
            );
            salaryExp.Submit();
            salaryExp.Approve(1L, 0);

            // 4. Paid SalaryPayment record (100 BHD)
            var salPayment = new SalaryPayment
            {
                SalaryProfileId = 1L,
                NetSalary = 100m,
                BasicSalary = 100m,
                PaymentDate = new DateTime(2026, 11, 14),
                Status = "Paid",
                Remarks = "October Salary"
            };

            context.Expenses.AddRange(rentExp, salaryExp);
            context.SalaryPayments.Add(salPayment);
            await context.SaveChangesAsync();

            // 5. Fetch Operational Profit and Loss for that day
            var pnl = await reportingService.GetOperationalProfitAndLossAsync(
                startDate: new DateTime(2026, 11, 14),
                endDate: new DateTime(2026, 11, 14),
                dealStatus: null,
                salesmanId: null,
                cancellationToken: default
            );

            // 6. Assertions:
            // Overhead must be 100m (rent only), NOT 200m (rent + salary)
            Assert.Equal(100m, pnl.TotalApprovedExpenses);
            // Payroll must be 100m
            Assert.Equal(100m, pnl.TotalPayrollExpenses);
            // Total Operating Expenses must be 200m (100m overhead + 100m payroll)
            Assert.Equal(200m, pnl.TotalOperatingExpenses);
            // Expense items list must contain only Office Rent, never Staff Salary
            Assert.Single(pnl.ExpenseItems);
            Assert.Equal("Office Rent", pnl.ExpenseItems[0].CategoryName);
            Assert.Equal(100m, pnl.ExpenseItems[0].TotalAmount);
        }

        private sealed class RecordingPnlSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
        {
            public DateTime? SummaryStartPassed { get; private set; }
            public DateTime? SummaryEndPassed { get; private set; }
            public DateTime? SalesmenStartPassed { get; private set; }
            public DateTime? SalesmenEndPassed { get; private set; }

            Task<OperationalBookingFinancialsSummaryResponse> ISalesPortalClient.GetBookingFinancialsSummaryAsync(
                DateTime? startDate,
                DateTime? endDate,
                string? dealStatus,
                long? salesmanId,
                CancellationToken ct)
            {
                SummaryStartPassed = startDate;
                SummaryEndPassed = endDate;

                return Task.FromResult(new OperationalBookingFinancialsSummaryResponse
                {
                    StartDate = startDate,
                    EndDate = endDate,
                    DealStatus = dealStatus ?? "all",
                    TotalBookingsCount = 2,
                    TotalSalesValue = 156.000m,
                    TotalSupplierCost = 100.000m,
                    TotalGrossProfit = 76.000m,
                    TotalFinalProfit = 56.000m,
                    TotalEstimatedProfit = 20.000m,
                    ServiceBreakdown = new List<ServiceBookingFinancialItem>
                    {
                        new() { ServiceType = "Flight", ServiceLabel = "Flights", BookingCount = 2, SalesAmount = 156.000m, CostAmount = 100.000m, ProfitAmount = 76.000m, FinalProfitAmount = 56.000m }
                    }
                });
            }

            Task<IEnumerable<SalesmanReportResponse>> ISalesPortalClient.GetSalesmenReportAsync(
                DateTime? startDate,
                DateTime? endDate,
                CancellationToken ct)
            {
                SalesmenStartPassed = startDate;
                SalesmenEndPassed = endDate;

                // Note TotalSalesValue differs (includes open/cancelled booked sales), while TotalFinalProfit matches 56.000m
                return Task.FromResult<IEnumerable<SalesmanReportResponse>>(new[]
                {
                    new SalesmanReportResponse { Id = 1, Name = "Salesman 1", TotalSalesValue = 350.000m, TotalFinalProfit = 56.000m }
                });
            }
        }

        [Fact]
        public async Task OperationalProfitAndLoss_UsesUtcShiftedBahrainBounds_DoesNotDoubleSubtractReturns_AndReconcilesIdentity()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"PnlUtcIdentityDb_{Guid.NewGuid():N}")
                .Options;

            using var context = new AccountsDbContext(dbOptions);

            // Seed Expense Headers including Asset purchase ("MG 5 STD 2026")
            var officeHeader = new ExpenseHeader { Name = "Office Expense", Category = "Expenses" };
            var assetHeader = new ExpenseHeader { Name = "MG 5 STD 2026", Category = "Asset" };
            context.ExpenseHeaders.AddRange(officeHeader, assetHeader);
            await context.SaveChangesAsync();

            var opExp = Expense.Create(
                expenseNumber: "EXP-OP-01",
                expenseCategoryId: officeHeader.Id,
                amount: 25.000m,
                description: "Office supplies",
                paymentMethod: PaymentMethod.Cash,
                expenseDate: new DateTime(2026, 12, 15),
                correlationId: "corr-op-01",
                createdBy: 1L);
            opExp.Submit();
            opExp.Approve(1L, 0);

            var assetExp = Expense.Create(
                expenseNumber: "EXP-ASSET-01",
                expenseCategoryId: assetHeader.Id,
                amount: 136.000m,
                description: "Vehicle asset installment",
                paymentMethod: PaymentMethod.Bank,
                expenseDate: new DateTime(2026, 12, 15),
                correlationId: "corr-asset-01",
                createdBy: 1L);
            assetExp.Submit();
            assetExp.Approve(1L, 0);
            context.Expenses.AddRange(opExp, assetExp);

            // Seed already-approved SalesReturn & PurchaseReturn in Dec 2026
            var sr = SalesReturn.Create(RecipientType.Head, 10, "TXSFLT000002", 70.000m, "Return", 1, serviceType: "Flight", externalReference: "TXSFLT000002");
            sr.Approve(1);
            var pr = PurchaseReturn.Create(1, "TXSFLT000002", 80.000m, "PR Return", 1, serviceType: "Flight", externalReference: "TXSFLT000002");
            pr.Approve(1);
            context.SalesReturns.Add(sr);
            context.PurchaseReturns.Add(pr);
            await context.SaveChangesAsync();

            var client = new RecordingPnlSalesPortalClient();
            var reportingService = new ReportingService(context, client);

            var pnl = await reportingService.GetOperationalProfitAndLossAsync(
                startDate: new DateTime(2026, 12, 1),
                endDate: new DateTime(2026, 12, 31),
                dealStatus: "all",
                salesmanId: null,
                cancellationToken: default);

            // Verify Bahrain UTC+3 conversion: Dec 1 00:00+03 => Nov 30 21:00Z; Dec 31 23:59:59.9999999+03 => Dec 31 20:59:59.9999999Z
            Assert.Equal(new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc), client.SummaryStartPassed);
            Assert.Equal(new DateTime(2026, 12, 31, 20, 59, 59, DateTimeKind.Utc).AddTicks(9999999), client.SummaryEndPassed);
            Assert.Equal(client.SummaryStartPassed, client.SalesmenStartPassed);
            Assert.Equal(client.SummaryEndPassed, client.SalesmenEndPassed);

            // Verify returns were not double-subtracted and NetRevenue - NetCostOfSales == GrossProfit
            Assert.Equal(0m, pnl.ApprovedSalesReturns);
            Assert.Equal(0m, pnl.ApprovedPurchaseReturns);
            Assert.Equal(156.000m, pnl.NetRevenue);
            Assert.Equal(100.000m, pnl.NetCostOfSales);
            Assert.Equal(56.000m, pnl.GrossProfit);
            Assert.Equal(pnl.NetRevenue - pnl.NetCostOfSales, pnl.FinalizedGrossProfit);
            Assert.True(pnl.Reconciled);
            Assert.Equal(0m, pnl.ReconciliationDifference);

            // Asset category (136.000) must be excluded; only Office Expense (25.000) counts in overhead
            Assert.Equal(25.000m, pnl.TotalApprovedExpenses);
            Assert.Single(pnl.ExpenseItems);
            Assert.Equal("Office Expense", pnl.ExpenseItems[0].CategoryName);
        }
    }
}
