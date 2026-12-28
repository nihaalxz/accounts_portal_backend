using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Contracts.SupplierPayments;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class SupplierPaymentCancellationServiceTests
    {
        private sealed class RecordingCancelSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
        {
            public VisaApplicationDetailResponse? Visa { get; set; }
            public FlightBookingDetailResponse? Flight { get; set; }
            public List<(long PaymentId, string? ServiceType, string? ExternalRef, string? Reason)> CancelledNotifications { get; } = new();
            public List<(string? ServiceType, string? ExternalRef)> RefreshedProfitCalls { get; } = new();

            Task<VisaApplicationDetailResponse?> ISalesPortalClient.GetVisaApplicationByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Visa != null && Visa.Id == id ? Visa : null);

            Task<FlightBookingDetailResponse?> ISalesPortalClient.GetFlightBookingByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Flight != null && Flight.Id == id ? Flight : null);

            Task ISalesPortalClient.NotifySupplierPaymentCancelledAsync(
                long paymentId,
                string? serviceType,
                string? externalReference,
                string? reason,
                CancellationToken cancellationToken)
            {
                CancelledNotifications.Add((paymentId, serviceType, externalReference, reason));
                return Task.CompletedTask;
            }

            Task ISalesPortalClient.NotifySupplierPaymentApprovedAsync(
                string? serviceType,
                string? externalReference,
                CancellationToken cancellationToken)
            {
                RefreshedProfitCalls.Add((serviceType, externalReference));
                return Task.CompletedTask;
            }
        }

        private sealed class DirectExecutor : ITransactionalExecutor
        {
            public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
                => action(cancellationToken);
        }

        private static AccountsDbContext CreateDb()
        {
            var opts = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase("SpCancelTest_" + Guid.NewGuid().ToString("N"))
                .Options;
            return new AccountsDbContext(opts);
        }

        public class TestAsyncProxy<T> : DispatchProxy where T : class
        {
            public static T Create() => Create<T, TestAsyncProxy<T>>();

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                var returnType = targetMethod!.ReturnType;
                if (returnType == typeof(Task)) return Task.CompletedTask;
                if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    var resultType = returnType.GetGenericArguments()[0];
                    var defaultVal = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, new[] { defaultVal });
                }
                return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
            }
        }

        private static SupplierPaymentCancellationService CreateService(AccountsDbContext db, RecordingCancelSalesPortalClient salesClient)
        {
            return new SupplierPaymentCancellationService(
                db,
                new DirectExecutor(),
                salesClient,
                TestAsyncProxy<ILedgerNotificationService>.Create(),
                TestAsyncProxy<IWalletNotificationService>.Create(),
                TestAsyncProxy<IOutstandingNotificationService>.Create());
        }

        private static async Task<(AccountsUser Accountant, AccountsUser Master, Supplier Supplier, SupplierPayment Payment)> SeedApprovedWalletPaymentAsync(
            AccountsDbContext db,
            decimal initialWallet = 89.642m,
            decimal paymentAmount = 10.358m,
            string serviceType = "Visa",
            string externalRef = "12451",
            PaymentMethod method = PaymentMethod.Wallet,
            bool isWalkIn = false)
        {
            var acc = new AccountsUser { Name = "Accountant One", Email = "acc1@test.local", PasswordHash = "hash", UserType = "Accounts", IsActive = true };
            var master = new AccountsUser { Name = "Master One", Email = "master@test.local", PasswordHash = "hash", UserType = "master_accountant", IsActive = true };
            db.Users.AddRange(acc, master);

            var supplier = new Supplier { Name = "devsupplier1", Code = "334", IsVerified = true };
            supplier.SetInitialWallet(initialWallet);
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();

            var sp = SupplierPayment.Create(
                supplierId: isWalkIn ? null : supplier.Id,
                amount: paymentAmount,
                paymentMethod: method,
                requestedByUserId: acc.Id,
                referenceNumber: "TXSVISA12451",
                externalReference: externalRef,
                serviceType: serviceType,
                description: "Visa govt fee",
                initialStatus: FinancialTransactionStatus.Pending,
                isWalkIn: isWalkIn,
                supplierName: isWalkIn ? "Walk-in Agent" : supplier.Name);
            sp.Approve(master.Id);
            db.SupplierPayments.Add(sp);

            var origTx = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                paymentAmount,
                method,
                acc.Id,
                referenceType: TransactionReferenceType.Visa,
                referenceId: externalRef,
                description: "Visa govt fee",
                supplierId: isWalkIn ? null : supplier.Id,
                supplierName: supplier.Name,
                initialStatus: FinancialTransactionStatus.Pending);
            origTx.Approve(master.Id);
            db.Transactions.Add(origTx);
            await db.SaveChangesAsync();

            return (acc, master, supplier, sp);
        }

        [Fact]
        public async Task AccountantRequest_And_MasterApprove_RecreditsSupplierWallet_AndCancelsPayment()
        {
            using var db = CreateDb();
            var salesClient = new RecordingCancelSalesPortalClient
            {
                Visa = new VisaApplicationDetailResponse(
                    Id: 12451, UserId: 1, CountryId: 1, VisaPackId: 1, VisaPackName: "30D",
                    ClientType: "customer", Agent: null, AgentId: null, HeadId: 50, HeadName: "Head 50",
                    ProcessingStatus: "approved", PaymentStatus: "success", VisaDocument: null,
                    ApprovalNote: null, RejectionDocument: null, RejectionNote: null, RefundNote: null,
                    PayableAmount: 52.000m, ExpectedSupplierCost: 10.358m, Profit: 41.642m,
                    SupplierId: null, SupplierName: null, RejectionFee: 0m, PaymentProof: null,
                    CreatedAt: DateTime.UtcNow, UpdatedAt: null, Applicants: new List<VisaApplicantResponse>(),
                    DocumentNumber: "TXSVISA12451", IsDealClosed: false, OperationClosed: false)
            };
            var (acc, master, supplier, sp) = await SeedApprovedWalletPaymentAsync(db);
            var svc = CreateService(db, salesClient);

            // 1. Accountant requests cancellation -> Pending, wallet untouched
            var pending = await svc.CreateRequestAsync(
                new CreateSupplierPaymentCancellationRequest(sp.Id, "Wrong supplier cost entered", DirectApprove: false),
                acc.Id,
                isMasterAccountant: false);

            Assert.Equal("Pending", pending.Status);
            Assert.Equal(10.358m, pending.Amount);
            Assert.Equal("TXSVISA12451", pending.BookingDocumentNumber);
            Assert.Equal(89.642m, (await db.Suppliers.FirstAsync(s => s.Id == supplier.Id)).Wallet);
            Assert.Equal(FinancialTransactionStatus.Approved, (await db.SupplierPayments.FirstAsync(p => p.Id == sp.Id)).Status);

            // 2. Master Accountant approves -> Payment Cancelled, Wallet recredited to 100.000, Sales Portal notified
            var approved = await svc.ApproveAsync(pending.Id, new ReviewSupplierPaymentCancellationRequest("Verified mistake"), master.Id);

            Assert.Equal("Approved", approved.Status);
            var updatedSupplier = await db.Suppliers.FirstAsync(s => s.Id == supplier.Id);
            Assert.Equal(100.000m, updatedSupplier.Wallet);

            var updatedPayment = await db.SupplierPayments.FirstAsync(p => p.Id == sp.Id);
            Assert.Equal(FinancialTransactionStatus.Cancelled, updatedPayment.Status);
            Assert.Equal(master.Id, updatedPayment.CancelledByUserId);
            Assert.Equal("Verified mistake", updatedPayment.CancellationReason);

            var reversalTx = await db.Transactions
                .Where(t => t.SupplierId == supplier.Id && t.TransactionType == FinancialTransactionType.Incoming)
                .FirstOrDefaultAsync();
            Assert.NotNull(reversalTx);
            Assert.Equal(10.358m, reversalTx!.Amount);
            Assert.Equal(PaymentMethod.Wallet, reversalTx.PaymentMethod);
            Assert.Equal(100.000m, reversalTx.BalanceAfter);
            Assert.NotNull(reversalTx.OriginalTransactionId);

            Assert.Single(salesClient.CancelledNotifications);
            Assert.Single(salesClient.RefreshedProfitCalls);
        }

        [Fact]
        public async Task MasterAccountant_DirectApprove_And_RoleGuard_Work()
        {
            using var db = CreateDb();
            var salesClient = new RecordingCancelSalesPortalClient();
            var (acc, master, supplier, sp) = await SeedApprovedWalletPaymentAsync(db, initialWallet: 0m, paymentAmount: 25.000m, serviceType: "Flight", externalRef: "99");
            var svc = CreateService(db, salesClient);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                svc.CreateRequestAsync(new CreateSupplierPaymentCancellationRequest(sp.Id, "test", DirectApprove: true), acc.Id, isMasterAccountant: false));

            var res = await svc.CreateRequestAsync(new CreateSupplierPaymentCancellationRequest(sp.Id, "Direct cancel", DirectApprove: true), master.Id, isMasterAccountant: true);
            Assert.Equal("Approved", res.Status);
            Assert.Equal(25.000m, (await db.Suppliers.FirstAsync(s => s.Id == supplier.Id)).Wallet);
            Assert.Equal(FinancialTransactionStatus.Cancelled, (await db.SupplierPayments.FirstAsync(p => p.Id == sp.Id)).Status);
        }

        [Fact]
        public async Task WalkIn_Or_BankTransfer_Or_OverlappingPurchaseReturn_AreRejected()
        {
            using var db = CreateDb();
            var salesClient = new RecordingCancelSalesPortalClient();
            var svc = CreateService(db, salesClient);

            var (acc, _, _, walkInSp) = await SeedApprovedWalletPaymentAsync(db, method: PaymentMethod.BankTransfer, isWalkIn: true);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.CreateRequestAsync(new CreateSupplierPaymentCancellationRequest(walkInSp.Id, "walkin"), acc.Id, false));

            var (_, _, _, bankSp) = await SeedApprovedWalletPaymentAsync(db, method: PaymentMethod.BankTransfer, isWalkIn: false, externalRef: "200");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.CreateRequestAsync(new CreateSupplierPaymentCancellationRequest(bankSp.Id, "bank"), acc.Id, false));

            var (_, master, sup3, walletSp) = await SeedApprovedWalletPaymentAsync(db, paymentAmount: 30m, method: PaymentMethod.Wallet, isWalkIn: false, externalRef: "300");
            var pr = PurchaseReturn.Create(sup3.Id, "300", 10m, "Partial refund", acc.Id, externalReference: "300", serviceType: "Visa");
            pr.Approve(master.Id);
            db.PurchaseReturns.Add(pr);
            await db.SaveChangesAsync();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.CreateRequestAsync(new CreateSupplierPaymentCancellationRequest(walletSp.Id, "overlap"), acc.Id, false));
            Assert.Contains("Purchase Returns", ex.Message);
        }

        [Fact]
        public async Task RejectAsync_KeepsPaymentApproved_And_WalletUnchanged()
        {
            using var db = CreateDb();
            var salesClient = new RecordingCancelSalesPortalClient();
            var (acc, master, supplier, sp) = await SeedApprovedWalletPaymentAsync(db, initialWallet: 50m, paymentAmount: 12m, externalRef: "400");
            var svc = CreateService(db, salesClient);

            var req = await svc.CreateRequestAsync(new CreateSupplierPaymentCancellationRequest(sp.Id, "Cancel please"), acc.Id, false);
            var rejected = await svc.RejectAsync(req.Id, new ReviewSupplierPaymentCancellationRequest("Already consumed"), master.Id);

            Assert.Equal("Rejected", rejected.Status);
            Assert.Equal(50m, (await db.Suppliers.FirstAsync(s => s.Id == supplier.Id)).Wallet);
            Assert.Equal(FinancialTransactionStatus.Approved, (await db.SupplierPayments.FirstAsync(p => p.Id == sp.Id)).Status);
            Assert.Empty(salesClient.CancelledNotifications);
        }
    }
}
