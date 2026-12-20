using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Expenses;
using TexasAccountsPortal.Contracts.OutstandingPayables;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class OutstandingPayablesTests
    {
        private static AccountsDbContext CreateInMemoryContext()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"OutstandingPayables_{Guid.NewGuid():N}")
                .Options;
            return new AccountsDbContext(options);
        }

        private static ExpenseService CreateExpenseService(AccountsDbContext db)
            => new(
                db,
                new NoOpBalanceService(),
                new NoOpExpenseApprovalService(),
                new LiabilityAwarePostingRuleResolver(),
                new StubDocNumberGenerator());

        [Fact]
        public async Task GetOverviewAsync_AutoDiscoversOnlyLiabilityHeaders_AndComputesSummaryCorrectly()
        {
            await using var db = CreateInMemoryContext();

            var tamkeenHeader = new ExpenseHeader { Name = "Tamkeen Loan", Category = "Liability", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            var emiHeader = new ExpenseHeader { Name = "Bank EMI", Category = "Liability", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            var assetHeader = new ExpenseHeader { Name = "MG 5 STD 2026", Category = "Asset", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            var expenseHeader = new ExpenseHeader { Name = "Office Rent", Category = "Expenses", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.ExpenseHeaders.AddRange(tamkeenHeader, emiHeader, assetHeader, expenseHeader);
            await db.SaveChangesAsync();

            var service = new OutstandingPayablesService(db, CreateExpenseService(db));

            var overview = await service.GetOverviewAsync();

            Assert.Equal(2, overview.Summary.TotalPartiesCount);
            Assert.Equal(2, overview.Summary.DueNotSetCount);
            Assert.Equal(2, overview.Items.Count);
            Assert.Contains(overview.Items, i => i.PartyName == "Tamkeen Loan" && i.Status == "Due Not Set");
            Assert.Contains(overview.Items, i => i.PartyName == "Bank EMI" && i.Status == "Due Not Set");
            Assert.DoesNotContain(overview.Items, i => i.PartyName == "MG 5 STD 2026");
            Assert.DoesNotContain(overview.Items, i => i.PartyName == "Office Rent");
        }

        [Fact]
        public async Task UpsertAndAdjustDue_TracksBalanceLeft_Status_AndImmutableAdjustmentHistory()
        {
            await using var db = CreateInMemoryContext();
            var user = new AccountsUser { Id = 10L, Name = "Nihal Accountant", UserType = "accountant" };
            var header = new ExpenseHeader { Name = "Tamkeen Facility", Category = "Liability", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.Users.Add(user);
            db.ExpenseHeaders.Add(header);
            await db.SaveChangesAsync();

            // Seed one approved treasury payout of 200.000 BHD against header
            var approvedPayout = Expense.Create(
                "TXSEXP000101", header.Id, 200m, "1st installment", PaymentMethod.Bank,
                BahrainTime.Today.AddDays(-10), "corr-tmk-1", user.Id, "BHD", sourceBankId: 1L);
            approvedPayout.Submit();
            approvedPayout.Approve(1L, 100L);
            db.Expenses.Add(approvedPayout);
            await db.SaveChangesAsync();

            var service = new OutstandingPayablesService(db, CreateExpenseService(db));

            // 1. Initial schedule setup: TotalDue = 1000, OpeningPaid = 100 -> TotalPaid = 300, BalanceLeft = 700
            var initial = await service.UpsertProfileAsync(
                header.Id,
                new UpsertOutstandingPayableRequest(
                    PayableType: "Tamkeen",
                    TotalDueAmount: 1000m,
                    OpeningPaidAmount: 100m,
                    InstallmentAmount: 100m,
                    NextDueDate: BahrainTime.Today.AddDays(5),
                    Frequency: "Monthly",
                    IsPaused: false,
                    Notes: "Contract #TMK-2026",
                    Reason: "Initial contract entry"),
                actorUserId: user.Id);

            Assert.Equal("Partially Paid", initial.Status);
            Assert.Equal(300m, initial.TotalPaidAmount);
            Assert.Equal(700m, initial.BalanceLeft);
            Assert.True(initial.HasScheduleConfigured);

            // 2. Increase due by 250 -> TotalDue = 1250, BalanceLeft = 950
            var afterIncrease = await service.AdjustDueAsync(
                header.Id,
                new AdjustOutstandingPayableDueRequest("increase", 250m, "Late penalty & expansion"),
                actorUserId: user.Id);
            Assert.Equal(1250m, afterIncrease.TotalDueAmount);
            Assert.Equal(950m, afterIncrease.BalanceLeft);

            // 3. Decrease due by 50 -> TotalDue = 1200, BalanceLeft = 900
            var afterDecrease = await service.AdjustDueAsync(
                header.Id,
                new AdjustOutstandingPayableDueRequest("decrease", 50m, "Waived fee"),
                actorUserId: user.Id);
            Assert.Equal(1200m, afterDecrease.TotalDueAmount);
            Assert.Equal(900m, afterDecrease.BalanceLeft);

            // 4. Set balance left to 0 -> TotalDue becomes 300 (matches TotalPaid), Status = Settled
            var settled = await service.AdjustDueAsync(
                header.Id,
                new AdjustOutstandingPayableDueRequest("set_balance_left", 0m, "Final settlement closure"),
                actorUserId: user.Id);
            Assert.Equal(300m, settled.TotalDueAmount);
            Assert.Equal(0m, settled.BalanceLeft);
            Assert.Equal("Settled", settled.Status);

            var detail = await service.GetDetailAsync(header.Id);
            Assert.NotNull(detail);
            Assert.Equal(4, detail!.Adjustments.Count);
            Assert.Equal("SetBalanceLeft", detail.Adjustments[0].AdjustmentType);
            Assert.Equal("Nihal Accountant", detail.Adjustments[0].CreatedByName);
        }

        [Fact]
        public async Task OverpaymentGuard_BlocksPaymentExceedingBalanceLeft_BothOnCreateAndHelperValidation()
        {
            await using var db = CreateInMemoryContext();
            var header = new ExpenseHeader { Name = "Car Loan EMI", Category = "Liability", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.ExpenseHeaders.Add(header);
            await db.SaveChangesAsync();

            db.OutstandingPayableProfiles.Add(new OutstandingPayableProfile
            {
                ExpenseHeaderId = header.Id,
                PayableType = "EMI",
                TotalDueAmount = 500m,
                OpeningPaidAmount = 200m,
                Frequency = "Monthly",
                CreatedBy = 1L,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            // Approved 100 -> Paid = 300, BalanceLeft = 200
            var paid = Expense.Create(
                "TXSEXP000201", header.Id, 100m, "Part EMI", PaymentMethod.Cash,
                BahrainTime.Today, "corr-emi-1", 1L, "BHD", sourceAccountId: 1L);
            paid.Submit();
            paid.Approve(1L, 200L);
            db.Expenses.Add(paid);
            await db.SaveChangesAsync();

            var expenseService = CreateExpenseService(db);
            var payablesService = new OutstandingPayablesService(db, expenseService);

            // Attempting to pay 201 BHD when BalanceLeft is 200 BHD must throw InvalidOperationException
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                payablesService.RecordPaymentAsync(
                    header.Id,
                    new PayOutstandingPayableRequest(
                        Amount: 201m,
                        Description: "Excess payment",
                        PaymentMethod: "cash",
                        SourceAccountId: 1L,
                        SourceBankId: null,
                        Notes: null,
                        ExpenseDate: BahrainTime.Today),
                    actorUserId: 2L,
                    correlationId: "corr-overpay"));

            // Direct helper check for Master approval step also throws when exceeding remaining due
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                LiabilityPayableGuardHelper.ValidatePaymentWithinRemainingDueAsync(db, header, 205m, CancellationToken.None));

            // Paying exact remaining 200 BHD succeeds cleanly and transitions to PendingApproval
            var created = await payablesService.RecordPaymentAsync(
                header.Id,
                new PayOutstandingPayableRequest(
                    Amount: 200m,
                    Description: "Exact final EMI",
                    PaymentMethod: "cash",
                    SourceAccountId: 1L,
                    SourceBankId: null,
                    Notes: null,
                    ExpenseDate: BahrainTime.Today),
                actorUserId: 2L,
                correlationId: "corr-exact-pay");

            Assert.Equal(200m, created.Amount);
            Assert.Equal("pendingapproval", created.Status);

            var detailAfterSubmit = await payablesService.GetDetailAsync(header.Id);
            Assert.NotNull(detailAfterSubmit);
            Assert.Equal(200m, detailAfterSubmit!.Payable.PendingAmount);
            Assert.Equal(200m, detailAfterSubmit.Payable.BalanceLeft); // Still 200 until Master approves
        }

        [Fact]
        public async Task CreateExpenseHeader_MasterWithPayableSetup_CreatesHeaderAndInitialScheduleImmediately()
        {
            await using var db = CreateInMemoryContext();
            db.Users.AddRange(
                new AccountsUser { Id = 1L, Name = "Master", UserType = "master_accountant" },
                new AccountsUser { Id = 2L, Name = "Accountant", UserType = "accountant" });
            await db.SaveChangesAsync();

            var expenseService = CreateExpenseService(db);

            // Master creates Liability header with initial due setup -> immediate profile + adjustment
            var masterResp = await expenseService.CreateExpenseHeaderAsync(
                new CreateExpenseHeaderRequest(
                    Name: "Tamkeen Support 2026",
                    Category: "Liability",
                    Description: "Gov loan facility",
                    PayableSetup: new OutstandingPayableSetupDto(
                        PayableType: "Tamkeen",
                        TotalDueAmount: 3000m,
                        OpeningPaidAmount: 500m,
                        InstallmentAmount: 250m,
                        NextDueDate: BahrainTime.Today.AddMonths(1),
                        Frequency: "Monthly",
                        Notes: "Approved grant repayment")),
                actorUserId: 1L,
                cancellationToken: CancellationToken.None);

            Assert.True(masterResp.Id > 0);
            var profile = await db.OutstandingPayableProfiles.FirstOrDefaultAsync(p => p.ExpenseHeaderId == masterResp.Id);
            Assert.NotNull(profile);
            Assert.Equal("Tamkeen", profile!.PayableType);
            Assert.Equal(3000m, profile.TotalDueAmount);
            Assert.Equal(500m, profile.OpeningPaidAmount);

            var adj = await db.OutstandingPayableAdjustments.FirstOrDefaultAsync(a => a.ExpenseHeaderId == masterResp.Id);
            Assert.NotNull(adj);
            Assert.Equal("InitialDue", adj!.AdjustmentType);

            // Normal accountant submits PendingApproval instead of immediate creation
            var normalResp = await expenseService.CreateExpenseHeaderAsync(
                new CreateExpenseHeaderRequest(
                    Name: "Pending EMI Header",
                    Category: "Liability",
                    Description: "Queued header",
                    PayableSetup: new OutstandingPayableSetupDto("EMI", 1000m, 0m, null, null, "Monthly", null)),
                actorUserId: 2L,
                cancellationToken: CancellationToken.None);

            Assert.Equal(0L, normalResp.Id);
            Assert.Contains("Pending Approval", normalResp.Name);
            Assert.Single(db.PendingApprovals, p => p.EntityType == "payment_header" && p.Status == "pending");
        }

        [Fact]
        public async Task OperationalProfitAndLoss_ExcludesLiabilityRepaymentsFromOperatingExpenses()
        {
            await using var db = CreateInMemoryContext();
            var reportingService = new ReportingService(db, new FakeSalesPortalClient());

            var rentHeader = new ExpenseHeader { Name = "Office Rent", Category = "Expenses", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            var liabilityHeader = new ExpenseHeader { Name = "Tamkeen EMI", Category = "Liability", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.ExpenseHeaders.AddRange(rentHeader, liabilityHeader);
            await db.SaveChangesAsync();

            var rentExp = Expense.Create(
                "TXSEXP000301", rentHeader.Id, 150m, "Rent", PaymentMethod.Bank,
                new DateTime(2026, 12, 10), "corr-rent", 1L, "BHD", sourceBankId: 1L);
            rentExp.Submit();
            rentExp.Approve(1L, 0L);

            var liabilityExp = Expense.Create(
                "TXSEXP000302", liabilityHeader.Id, 500m, "Tamkeen principal repayment", PaymentMethod.Bank,
                new DateTime(2026, 12, 10), "corr-liab", 1L, "BHD", sourceBankId: 1L);
            liabilityExp.Submit();
            liabilityExp.Approve(1L, 0L);

            db.Expenses.AddRange(rentExp, liabilityExp);
            await db.SaveChangesAsync();

            var pnl = await reportingService.GetOperationalProfitAndLossAsync(
                startDate: new DateTime(2026, 12, 10),
                endDate: new DateTime(2026, 12, 10),
                dealStatus: null,
                salesmanId: null,
                cancellationToken: CancellationToken.None);

            Assert.Equal(150m, pnl.TotalApprovedExpenses);
            Assert.Single(pnl.ExpenseItems);
            Assert.Equal("Office Rent", pnl.ExpenseItems[0].CategoryName);
            Assert.DoesNotContain(pnl.ExpenseItems, item => item.CategoryName == "Tamkeen EMI");
        }

        private sealed class StubDocNumberGenerator : IDocumentNumberGenerator
        {
            private int _seq = 900;

            public Task<string> GenerateDocumentNumberAsync(string prefix, string sequenceName, CancellationToken ct = default)
                => Task.FromResult($"{prefix}{++_seq:D6}");
        }

        private sealed class NoOpBalanceService : IAccountBalanceService
        {
            public Task ValidateSufficientBalanceAsync(PaymentMethod method, long? sourceAccountId, long? sourceBankId, decimal amount, CancellationToken cancellationToken)
                => Task.CompletedTask;

            public Task DebitAsync(PaymentMethod method, long? sourceAccountId, long? sourceBankId, decimal amount, CancellationToken cancellationToken)
                => Task.CompletedTask;

            public Task CreditAsync(PaymentMethod method, long? sourceAccountId, long? sourceBankId, decimal amount, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }

        private sealed class NoOpExpenseApprovalService : IExpenseApprovalService
        {
            public Task<ExpenseResponse> ApproveExpenseAsync(long id, long actorUserId, string idempotencyKey, string? rowVersion, CancellationToken cancellationToken)
                => throw new NotSupportedException();

            public Task<ExpenseResponse> RejectExpenseAsync(long id, long actorUserId, RejectExpenseRequest request, CancellationToken cancellationToken)
                => throw new NotSupportedException();
        }

        private sealed class LiabilityAwarePostingRuleResolver : IPostingRuleResolver
        {
            public PostingInstruction ResolveInstruction(string categoryBucket, string? supplierPaymentType = null)
                => new(FinancialDirection.Outgoing, false, categoryBucket, categoryBucket);
        }
    }
}
