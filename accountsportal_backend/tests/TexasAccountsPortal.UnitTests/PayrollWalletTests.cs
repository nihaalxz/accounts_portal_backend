using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Payroll;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class PayrollWalletTests
    {
        private static AccountsDbContext CreateInMemoryContext()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"PayrollWalletTests_{Guid.NewGuid():N}")
                .Options;
            return new AccountsDbContext(options);
        }

        private static PayrollService CreateService(AccountsDbContext db)
        {
            var salesProxy = StubProxy<ISalesPortalClient>.Create((_, _) => throw new NotSupportedException());
            var opsProxy = StubProxy<IOperationalPortalClient>.Create((_, _) => throw new NotSupportedException());
            return new PayrollService(db, salesProxy, opsProxy, new FixedDocNoGenerator());
        }

        private static async Task<(long masterId, long normalId, long cashAccountId)> SeedActorsAndCashAsync(AccountsDbContext db)
        {
            var master = new AccountsUser
            {
                Id = 1L,
                Name = "Master User",
                Email = "master@texas.com",
                UserType = "master_accountant",
                IsActive = true
            };
            var normal = new AccountsUser
            {
                Id = 2L,
                Name = "Staff Accountant",
                Email = "acc@texas.com",
                UserType = "Accounts",
                IsActive = true
            };
            var staffUser = new AccountsUser
            {
                Id = 10L,
                Name = "Employee One",
                Email = "emp1@texas.com",
                UserType = "Accounts",
                IsActive = true
            };
            var cash = new Account
            {
                Id = 1L,
                Name = "Main Drawer",
                Type = AccountType.Cash,
                IsActive = true
            };
            cash.InitializeBalance(5000m);

            db.Users.AddRange(master, normal, staffUser);
            db.Accounts.Add(cash);
            await db.SaveChangesAsync();
            return (master.Id, normal.Id, cash.Id);
        }

        [Fact]
        public async Task PaidBeforeMonthEnd_ThenMonthEndAccrual_ProducesExpectedSignedBalances_AndIsIdempotent()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var profile = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                PortalType: "Account",
                PortalUserId: 10L,
                EmployeeCode: "EMP-10",
                BasicSalary: 200m,
                DefaultMonthlyIncentive: 0m,
                Currency: "BHD",
                EffectiveFrom: new DateTime(2026, 11, 1),
                Remarks: null));

            Assert.Equal(0m, profile.Wallet);

            // Pay 100 before month-end -> wallet becomes +100
            await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                SalaryProfileId: profile.Id,
                PayrollMonth: 11,
                PayrollYear: 2026,
                BasicSalary: 100m,
                Incentive: 0m,
                Bonus: 0m,
                Allowance: 0m,
                Deduction: 0m,
                PaymentMethod: "Cash Account",
                CashAccountId: cashId,
                BankAccountId: null,
                TransactionReference: null,
                PaymentDate: new DateTime(2026, 11, 15),
                Status: "Paid",
                Remarks: "Mid-month advance",
                PayoutType: "SalaryPayout"), masterId);

            var midMonth = await service.GetSalaryProfileByIdAsync(profile.Id);
            Assert.Equal(100m, midMonth!.Wallet);

            // Month-end accrual posts -200 -> +100 - 200 = -100 owed
            var accrual1 = await service.RunMonthlyAccrualAsync(new RunMonthlyAccrualRequest(11, 2026), masterId);
            Assert.Equal(1, accrual1.AccruedCount);
            Assert.Equal(200m, accrual1.TotalAccruedAmount);

            var monthEnd = await service.GetSalaryProfileByIdAsync(profile.Id);
            Assert.Equal(-100m, monthEnd!.Wallet);

            // Running same month-end again is idempotent
            var accrual2 = await service.RunMonthlyAccrualAsync(new RunMonthlyAccrualRequest(11, 2026), masterId);
            Assert.Equal(0, accrual2.AccruedCount);
            Assert.Equal(1, accrual2.SkippedCount);

            var stillMonthEnd = await service.GetSalaryProfileByIdAsync(profile.Id);
            Assert.Equal(-100m, stillMonthEnd!.Wallet);
        }

        [Fact]
        public async Task MonthEndAccrual_WithoutPayment_CarriesForwardUnpaidArrears()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, _) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var profile = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                "Account", 10L, "EMP-10", 200m, 0m, "BHD", new DateTime(2026, 10, 1), null));

            await service.RunMonthlyAccrualAsync(new RunMonthlyAccrualRequest(10, 2026), masterId);
            Assert.Equal(-200m, (await service.GetSalaryProfileByIdAsync(profile.Id))!.Wallet);

            await service.RunMonthlyAccrualAsync(new RunMonthlyAccrualRequest(11, 2026), masterId);
            Assert.Equal(-400m, (await service.GetSalaryProfileByIdAsync(profile.Id))!.Wallet);
        }

        [Fact]
        public async Task OpeningBalance_Deduction_AndExtraIncentive_AdjustWalletCorrectly()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, _) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var profile = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                "Account", 10L, "EMP-10", 200m, 0m, "BHD", new DateTime(2026, 11, 1), null, OpeningBalance: -200m));

            Assert.Equal(-200m, profile.Wallet);

            // Deduct 25 -> -175
            await service.RecordWalletAdjustmentAsync(
                profile.Id,
                new WalletAdjustmentRequest("Deduction", 25m, "Late penalty", 11, 2026),
                masterId);
            Assert.Equal(-175m, (await service.GetSalaryProfileByIdAsync(profile.Id))!.Wallet);

            // Credit extra incentive 50 -> -225
            await service.RecordWalletAdjustmentAsync(
                profile.Id,
                new WalletAdjustmentRequest("ExtraIncentive", 50m, "Target bonus", 11, 2026),
                masterId);
            Assert.Equal(-225m, (await service.GetSalaryProfileByIdAsync(profile.Id))!.Wallet);
        }

        [Fact]
        public async Task DirectExtraIncentivePayout_PreservesBasicSalaryWalletAndDebitsCash()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var profile = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                "Account", 10L, "EMP-10", 200m, 0m, "BHD", new DateTime(2026, 11, 1), null, OpeningBalance: -200m));

            await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                profile.Id, 11, 2026, 0m, 50m, 0m, 0m, 0m,
                "Cash Account", cashId, null, null, new DateTime(2026, 11, 20), "Paid", "Spot incentive", "ExtraIncentive"),
                masterId);

            var after = await service.GetSalaryProfileByIdAsync(profile.Id);
            Assert.Equal(-200m, after!.Wallet);

            var cash = await db.Accounts.FirstAsync(a => a.Id == cashId);
            Assert.Equal(4950m, cash.CurrentBalance);

            var statement = await service.GetStaffWalletStatementAsync(profile.Id);
            Assert.Equal(3, statement!.Transactions.Count); // OpeningBalance + ExtraIncentiveAccrual + ExtraIncentivePayout
        }

        [Fact]
        public async Task PendingPayout_UpdatesWalletOnlyWhenApproved()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, normalId, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var profile = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                "Account", 10L, "EMP-10", 200m, 0m, "BHD", new DateTime(2026, 11, 1), null, OpeningBalance: -200m));

            var pending = await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                profile.Id, 11, 2026, 100m, 0m, 0m, 0m, 0m,
                "Cash Account", cashId, null, null, new DateTime(2026, 11, 20), "Pending", "Partial payout"),
                normalId);

            Assert.Equal("Pending", pending.Status);
            Assert.Equal(-200m, (await service.GetSalaryProfileByIdAsync(profile.Id))!.Wallet);

            var paid = await service.UpdateSalaryPaymentStatusAsync(
                pending.Id,
                new UpdateSalaryPaymentStatusRequest("Paid", "Approved"),
                masterId);

            Assert.Equal("Paid", paid.Status);
            Assert.Equal(-100m, (await service.GetSalaryProfileByIdAsync(profile.Id))!.Wallet);
        }

        [Fact]
        public async Task NonPortalOtherStaff_CreatesProfileWithoutCodeOrCurrency_AndSupportsWalletFlows()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var driver = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                PortalType: "Other",
                PortalUserId: 0L,
                EmployeeCode: null,
                BasicSalary: 180m,
                DefaultMonthlyIncentive: 0m,
                Currency: null,
                EffectiveFrom: new DateTime(2026, 11, 1),
                Remarks: "Company van driver",
                OpeningBalance: null,
                EmployeeName: "Rashid Khan",
                EmployeeEmail: "33112233",
                Designation: "Driver"));

            Assert.Equal("Other", driver.PortalType);
            Assert.Equal(0L, driver.PortalUserId);
            Assert.Equal("Rashid Khan", driver.EmployeeName);
            Assert.Equal("Driver", driver.Designation);
            Assert.Equal("BHD", driver.Currency);
            Assert.StartsWith("OTH-", driver.EmployeeCode);

            await service.RunMonthlyAccrualAsync(new RunMonthlyAccrualRequest(11, 2026), masterId);
            Assert.Equal(-180m, (await service.GetSalaryProfileByIdAsync(driver.Id))!.Wallet);

            var paid = await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                driver.Id, 11, 2026, 180m, 0m, 0m, 0m, 0m,
                "Cash Account", cashId, null, null, new DateTime(2026, 11, 30), "Paid", null, "SalaryPayout"),
                masterId);

            Assert.Equal("Rashid Khan", paid.EmployeeName);
            Assert.Equal(0m, (await service.GetSalaryProfileByIdAsync(driver.Id))!.Wallet);
        }

        [Fact]
        public async Task PayrollSchedule_UpdatesAndCustomTransactionDate_WorksCleanly()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, _) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var def = await service.GetPayrollScheduleAsync();
            Assert.True(def.AutoAccrualEnabled);
            Assert.True(def.UseLastDayOfMonth);
            Assert.Equal(23, def.AccrualHourAst);
            Assert.Equal(TimeSpan.FromHours(3), def.NextScheduledRunAst.Offset);

            var updated = await service.UpdatePayrollScheduleAsync(
                new UpdatePayrollScheduleRequest(true, false, 25, 9),
                masterId);
            Assert.False(updated.UseLastDayOfMonth);
            Assert.Equal(25, updated.AccrualDayOfMonth);
            Assert.Equal(9, updated.AccrualHourAst);
            Assert.Equal(9, updated.NextScheduledRunAst.Hour);
            Assert.Equal(TimeSpan.FromHours(3), updated.NextScheduledRunAst.Offset);

            var profile = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                "Account", 10L, null, 200m, 0m, "BHD", new DateTime(2026, 11, 1), null));

            var customDate = new DateTime(2026, 11, 25, 9, 0, 0, DateTimeKind.Utc);
            var accrual = await service.RunMonthlyAccrualAsync(
                new RunMonthlyAccrualRequest(11, 2026, null, customDate),
                masterId);

            Assert.Single(accrual.CreatedTransactions);
            Assert.Equal(customDate, accrual.CreatedTransactions[0].CreatedAt);
        }

        [Fact]
        public async Task StaffWalletStatementDocumentBuilder_BuildsChronologicalModelAndFiltersDates()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var driver = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                PortalType: "Other",
                PortalUserId: 0L,
                EmployeeCode: null,
                BasicSalary: 200m,
                DefaultMonthlyIncentive: 0m,
                Currency: "BHD",
                EffectiveFrom: new DateTime(2026, 11, 1),
                Remarks: null,
                OpeningBalance: null,
                EmployeeName: "Sami Driver",
                EmployeeEmail: null,
                Designation: "Driver"));

            await service.RunMonthlyAccrualAsync(
                new RunMonthlyAccrualRequest(11, 2026, null, new DateTime(2026, 11, 5, 10, 0, 0, DateTimeKind.Utc)),
                masterId);

            await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                driver.Id, 11, 2026, 100m, 0m, 0m, 0m, 0m,
                "Cash Account", cashId, null, null, new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc), "Paid", "Partial", "SalaryPayout"),
                masterId);

            var builder = new TexasAccountsPortal.Application.Features.Documents.Builders.StaffWalletStatementDocumentBuilder(
                service,
                Microsoft.Extensions.Options.Options.Create(new TexasAccountsPortal.Application.Features.Documents.Models.DocumentOptions()));

            Assert.True(builder.CanBuild("report", "staff-wallet-statement"));

            var model = await builder.BuildAsync(new TexasAccountsPortal.Application.Features.Documents.Builders.DocumentBuildArgs
            {
                Category = "report",
                Type = "staff-wallet-statement",
                QueryParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["profileId"] = driver.Id.ToString()
                }
            });

            Assert.NotNull(model);
            Assert.Equal("SALARY STATEMENT", model!.Title);
            Assert.Equal("Sami Driver", model.CustomerName);
            Assert.DoesNotContain(model.MetaData, m => m.Key == "Employee Code" || m.Key == "Portal");
            Assert.Equal(2, model.Table.Rows.Count);
            Assert.Equal("MonthlyAccrual", model.Table.Rows[0][1]);
            Assert.Equal("SalaryPayout", model.Table.Rows[1][1]);
            Assert.Equal(4, model.SummaryCards.Count);
            Assert.Equal("-100.000 BHD", model.SummaryCards[3].Value);
        }

        [Fact]
        public async Task SalarySlipDocumentBuilder_BuildsPayslipModelCorrectly()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var driver = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                PortalType: "Other",
                PortalUserId: 0L,
                EmployeeCode: null,
                BasicSalary: 200m,
                DefaultMonthlyIncentive: 0m,
                Currency: "BHD",
                EffectiveFrom: new DateTime(2026, 11, 1),
                Remarks: null,
                OpeningBalance: null,
                EmployeeName: "Salim Driver",
                EmployeeEmail: null,
                Designation: "Driver"));

            var payment = await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                driver.Id, 11, 2026, 150m, 0m, 0m, 0m, 0m,
                "Cash Account", cashId, null, null, new DateTime(2026, 11, 20), "Paid", "Advance for November", "Advance"),
                masterId);

            var builder = new TexasAccountsPortal.Application.Features.Documents.Builders.SalarySlipDocumentBuilder(
                service,
                db,
                Microsoft.Extensions.Options.Options.Create(new TexasAccountsPortal.Application.Features.Documents.Models.DocumentOptions()));

            Assert.True(builder.CanBuild("receipt", "salary-slip"));

            var model = await builder.BuildAsync(new TexasAccountsPortal.Application.Features.Documents.Builders.DocumentBuildArgs
            {
                Category = "receipt",
                Type = "salary-slip",
                EntityId = payment.Id
            });

            Assert.NotNull(model);
            Assert.Equal("OFFICIAL PAYSLIP VOUCHER", model!.Title);
            Assert.Equal("Salim Driver", model.CustomerName);
            Assert.Equal(150m, model.Totals!.NetTotal);
            Assert.Single(model.Table.Rows);
        }

        [Fact]
        public async Task GetStaffWalletStatementAsync_ForSalesPortalStaff_ReturnsStatementAndAppliesFilters()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, _) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var salesProfile = new StaffSalaryProfile
            {
                PortalType = "Sales",
                PortalUserId = 42L,
                EmployeeName = "Amina Sales",
                EmployeeEmail = "amina.sales@texas.com",
                EmployeeCode = "SAL-42",
                Designation = "Senior Sales Executive",
                BasicSalary = 350m,
                DefaultMonthlyIncentive = 50m,
                Currency = "BHD",
                EffectiveFrom = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
                Status = "Active",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            salesProfile.DebitWallet(400m);
            salesProfile.CreditWallet(125m);
            db.StaffSalaryProfiles.Add(salesProfile);
            await db.SaveChangesAsync();

            db.StaffWalletTransactions.AddRange(
                new StaffWalletTransaction
                {
                    SalaryProfileId = salesProfile.Id,
                    TransactionType = StaffWalletTransactionTypes.MonthlyAccrual,
                    Amount = -400m,
                    BalanceBefore = 0m,
                    BalanceAfter = -400m,
                    PayrollMonth = 11,
                    PayrollYear = 2026,
                    Description = "November 2026 monthly salary + fixed incentive accrual",
                    CreatedBy = masterId,
                    CreatedAt = new DateTime(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc)
                },
                new StaffWalletTransaction
                {
                    SalaryProfileId = salesProfile.Id,
                    TransactionType = StaffWalletTransactionTypes.Advance,
                    Amount = 125m,
                    BalanceBefore = -400m,
                    BalanceAfter = -275m,
                    PayrollMonth = 11,
                    PayrollYear = 2026,
                    Description = "Mid-month salary advance",
                    Remarks = "Cash advance",
                    CreatedBy = masterId,
                    CreatedAt = new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc)
                });
            await db.SaveChangesAsync();

            var fullStatement = await service.GetStaffWalletStatementAsync(salesProfile.Id);
            Assert.NotNull(fullStatement);
            Assert.Equal("Sales", fullStatement!.Profile.PortalType);
            Assert.Equal(42L, fullStatement.Profile.PortalUserId);
            Assert.Equal(-275m, fullStatement.Profile.Wallet);
            Assert.Equal("Owed", fullStatement.Profile.WalletStatus);
            Assert.Equal(2, fullStatement.Transactions.Count);

            var advancesOnly = await service.GetStaffWalletStatementAsync(
                salesProfile.Id,
                month: 11,
                year: 2026,
                transactionType: StaffWalletTransactionTypes.Advance);
            Assert.NotNull(advancesOnly);
            Assert.Single(advancesOnly!.Transactions);
            Assert.Equal(125m, advancesOnly.Transactions[0].Amount);
        }

        [Fact]
        public async Task GetStaffWalletsAsync_TracksOpenCycleAdvancesUntilSettled_ThenResetsToZero()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, _, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var staff = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                PortalType: "Account",
                PortalUserId: 10L,
                EmployeeCode: "EMP-10",
                BasicSalary: 200m,
                DefaultMonthlyIncentive: 0m,
                Currency: "BHD",
                EffectiveFrom: new DateTime(2026, 11, 1),
                Remarks: null));

            // Pay 100 advance before November accrual -> Wallet = +100, TotalAdvancesPaid = 100, TotalPeriodAdvances = 100
            await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                staff.Id, 11, 2026, 100m, 0m, 0m, 0m, 0m,
                "Cash Account", cashId, null, null, new DateTime(2026, 11, 15), "Paid", "Partial advance", "Advance"),
                masterId);

            var beforeAccrual = await service.GetStaffWalletsAsync();
            Assert.Equal(100m, beforeAccrual.TotalAdvancesPaid);
            Assert.Equal(100m, beforeAccrual.TotalPeriodAdvances);
            Assert.Equal(1, beforeAccrual.PeriodAdvanceStaffCount);

            // Month-end accrual (-200) -> Wallet = -100 owed, TotalAdvancesPaid = 0, TotalPeriodAdvances stays 100 until settled
            await service.RunMonthlyAccrualAsync(new RunMonthlyAccrualRequest(11, 2026), masterId);

            var afterAccrual = await service.GetStaffWalletsAsync();
            Assert.Equal(100m, afterAccrual.TotalOwedToStaff);
            Assert.Equal(0m, afterAccrual.TotalAdvancesPaid);
            Assert.Equal(100m, afterAccrual.TotalPeriodAdvances);
            Assert.Equal(1, afterAccrual.PeriodAdvanceStaffCount);
            Assert.Equal(100m, afterAccrual.TotalPeriodPaidAmount);
            Assert.Equal(1, afterAccrual.PeriodPaidStaffCount);
            Assert.Equal(100m, afterAccrual.Wallets.Single().PeriodAdvances);
            Assert.Equal(100m, afterAccrual.Wallets.Single().PeriodPaidAmount);

            // Pay remaining 100 -> Wallet settles to 0, cycle advances/paid reset to 0
            await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                staff.Id, 11, 2026, 100m, 0m, 0m, 0m, 0m,
                "Cash Account", cashId, null, null, new DateTime(2026, 12, 2), "Paid", "Final Nov settlement", "SalaryPayout"),
                masterId);

            var afterSettlement = await service.GetStaffWalletsAsync();
            Assert.Equal(0m, afterSettlement.TotalOwedToStaff);
            Assert.Equal(0m, afterSettlement.TotalAdvancesPaid);
            Assert.Equal(0m, afterSettlement.TotalPeriodAdvances);
            Assert.Equal(0, afterSettlement.PeriodAdvanceStaffCount);
            Assert.Equal(0m, afterSettlement.TotalPeriodPaidAmount);
            Assert.Equal(0, afterSettlement.PeriodPaidStaffCount);
            Assert.Equal(0m, afterSettlement.Wallets.Single().PeriodAdvances);
            Assert.Equal(0m, afterSettlement.Wallets.Single().PeriodPaidAmount);
        }

        [Fact]
        public async Task ThreeStagePayoutWorkflow_HrSubmitsAmountDate_AccountantAssignsAccount_MasterApprovesAndDebits()
        {
            await using var db = CreateInMemoryContext();
            var (masterId, normalId, cashId) = await SeedActorsAndCashAsync(db);
            var service = CreateService(db);

            var staff = await service.CreateSalaryProfileAsync(new CreateSalaryProfileRequest(
                PortalType: "Account",
                PortalUserId: 10L,
                EmployeeCode: "EMP-10",
                BasicSalary: 200m,
                DefaultMonthlyIncentive: 0m,
                Currency: "BHD",
                EffectiveFrom: new DateTime(2026, 12, 1),
                Remarks: null));

            // 1. HR submits amount & date only (unassigned) -> PendingAccount, no Expense or balance debit
            var created = await service.CreateSalaryPaymentAsync(new CreateSalaryPaymentRequest(
                staff.Id, 12, 2026, 200m, 0m, 0m, 0m, 0m,
                "Unassigned", null, null, null, new DateTime(2026, 12, 14), "PendingAccount", "December payout", "SalaryPayout"),
                masterId);

            Assert.Equal("PendingAccount", created.Status);
            Assert.Equal("Unassigned", created.PaymentMethod);
            Assert.Null(created.CashAccountId);
            Assert.Null(created.BankAccountId);
            Assert.Empty(await db.Expenses.Where(e => e.CorrelationId == $"SalaryPayout_{created.Id}").ToListAsync());
            Assert.Equal(5000m, (await db.Accounts.SingleAsync(a => a.Id == cashId)).CurrentBalance);

            // Guard: cannot approve to Paid before account assignment
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.UpdateSalaryPaymentStatusAsync(created.Id, new UpdateSalaryPaymentStatusRequest("Paid", null), masterId));

            // 2. Normal Accountant assigns Cash Account -> moves to Pending & creates PendingApproval Expense; still no debit
            var assigned = await service.AssignSalaryPaymentAccountAsync(
                created.Id,
                new AssignSalaryPaymentAccountRequest("Cash Account", cashId, null, "CHQ-101", "Use main cash"),
                normalId);

            Assert.Equal("Pending", assigned.Status);
            Assert.Equal("Cash Account", assigned.PaymentMethod);
            Assert.Equal(cashId, assigned.CashAccountId);
            Assert.Equal("CHQ-101", assigned.TransactionReference);
            Assert.Equal(5000m, (await db.Accounts.SingleAsync(a => a.Id == cashId)).CurrentBalance);

            var linkedExpense = await db.Expenses.SingleOrDefaultAsync(e => e.CorrelationId == $"SalaryPayout_{created.Id}");
            Assert.NotNull(linkedExpense);
            Assert.Equal(ExpenseStatus.PendingApproval, linkedExpense!.Status);
            Assert.Equal(cashId, linkedExpense.SourceAccountId);

            // 3. Master Accountant performs final approval -> Paid, account debited, Expense approved, wallet updated
            var paid = await service.UpdateSalaryPaymentStatusAsync(
                created.Id,
                new UpdateSalaryPaymentStatusRequest("Paid", "Approved for disbursement"),
                masterId);

            Assert.Equal("Paid", paid.Status);
            Assert.Equal(4800m, (await db.Accounts.SingleAsync(a => a.Id == cashId)).CurrentBalance);

            var approvedExpense = await db.Expenses.SingleAsync(e => e.CorrelationId == $"SalaryPayout_{created.Id}");
            Assert.Equal(ExpenseStatus.Approved, approvedExpense.Status);
            Assert.Single(await db.StaffWalletTransactions.Where(t => t.SalaryPaymentId == created.Id).ToListAsync());
        }

        private sealed class FixedDocNoGenerator : IDocumentNumberGenerator
        {
            private int _seq = 1000;
            public Task<string> GenerateDocumentNumberAsync(string prefix, string sequenceName, CancellationToken ct = default)
                => Task.FromResult($"{prefix}{Interlocked.Increment(ref _seq):D6}");
        }

        private class StubProxy<T> : DispatchProxy where T : class
        {
            private Func<MethodInfo, object?[]?, object?> _handler = null!;
            public static T Create(Func<MethodInfo, object?[]?, object?> handler)
            {
                var proxy = Create<T, StubProxy<T>>();
                ((StubProxy<T>)(object)proxy)._handler = handler;
                return proxy;
            }
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
                => _handler(targetMethod!, args);
        }
    }
}
