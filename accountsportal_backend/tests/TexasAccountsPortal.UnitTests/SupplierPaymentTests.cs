using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.SupplierPayments;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class SupplierPaymentTests
    {
        [Fact]
        public void Create_ShouldInstantiateWithPendingStatusAndCorrectFields()
        {
            var payment = SupplierPayment.Create(
                supplierId: 1,
                amount: 150m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 10,
                sourceBankId: 2,
                externalReference: "booking_1"
            );

            Assert.Equal(FinancialTransactionStatus.Pending, payment.Status);
            Assert.Equal(150m, payment.Amount);
            Assert.Equal(1, payment.SupplierId);
            Assert.Equal(10, payment.RequestedByUserId);
            Assert.Equal(2, payment.SourceBankId);
            Assert.Equal("booking_1", payment.ExternalReference);
        }

        [Fact]
        public void Create_WithZeroAmount_ShouldBeAllowed()
        {
            var payment = SupplierPayment.Create(
                supplierId: 1,
                amount: 0m,
                paymentMethod: PaymentMethod.Credit,
                requestedByUserId: 10
            );

            Assert.Equal(0m, payment.Amount);
            Assert.Equal(FinancialTransactionStatus.Pending, payment.Status);
        }

        [Fact]
        public void Create_WithNegativeAmount_ShouldThrowArgumentException()
        {
            Assert.Throws<ArgumentException>(() => SupplierPayment.Create(
                supplierId: 1,
                amount: -10m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 10
            ));
        }

        [Fact]
        public void Approve_ShouldTransitionToApproved()
        {
            var payment = SupplierPayment.Create(
                supplierId: 1,
                amount: 150m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 10
            );

            payment.Approve(approvedByUserId: 99);

            Assert.Equal(FinancialTransactionStatus.Approved, payment.Status);
            Assert.Equal(99, payment.ApprovedByUserId);
            Assert.NotNull(payment.ApprovedAt);
        }

        [Fact]
        public void Approve_WhenNotPending_ShouldThrowInvalidOperationException()
        {
            var payment = SupplierPayment.Create(
                supplierId: 1,
                amount: 150m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 10
            );

            payment.Approve(approvedByUserId: 99);

            Assert.Throws<InvalidOperationException>(() => payment.Approve(approvedByUserId: 99));
        }

        [Fact]
        public void Reject_ShouldTransitionToRejectedWithReason()
        {
            var payment = SupplierPayment.Create(
                supplierId: 1,
                amount: 150m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 10
            );

            payment.Reject(rejectedByUserId: 88, reason: "Wrong invoice mapping");

            Assert.Equal(FinancialTransactionStatus.Rejected, payment.Status);
            Assert.Equal(88, payment.RejectedByUserId);
            Assert.Equal("Wrong invoice mapping", payment.RejectionReason);
            Assert.NotNull(payment.RejectedAt);
        }

        [Fact]
        public void Reject_WhenNotPending_ShouldThrowInvalidOperationException()
        {
            var payment = SupplierPayment.Create(
                supplierId: 1,
                amount: 150m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 10
            );

            payment.Reject(rejectedByUserId: 88, reason: "Reason");

            Assert.Throws<InvalidOperationException>(() => payment.Reject(rejectedByUserId: 88, reason: "Reason"));
        }

        [Fact]
        public void Create_WalkIn_ShouldAllowNullSupplierIdAndTrimSupplierName()
        {
            var payment = SupplierPayment.Create(
                supplierId: 99,
                amount: 45.500m,
                paymentMethod: PaymentMethod.Cash,
                requestedByUserId: 10,
                sourceAccountId: 1,
                sourceType: "account",
                externalReference: "36",
                serviceType: "flights",
                description: "Walk-in cab fee",
                isWalkIn: true,
                supplierName: "  Al Noor Limo  "
            );

            Assert.Null(payment.SupplierId);
            Assert.True(payment.IsWalkIn);
            Assert.Equal("Al Noor Limo", payment.SupplierName);
        }

        [Fact]
        public async Task PostSupplierPayment_WalkInCashByNormalAccountant_ShouldAutoApproveAndDebitCashWithoutSupplierWallet()
        {
            await using var db = CreateInMemoryDb();
            var (normalUser, cash, _, registeredSupplier) = await SeedBookingPayoutFixturesAsync(db);
            var service = CreateSettlementService(db);

            var response = await service.PostSupplierPaymentAsync(
                new CreateSupplierPaymentRequest(
                    SupplierId: null,
                    Amount: 35.250m,
                    PaymentMethod: "cash",
                    SourceAccountId: $"account_{cash.Id}",
                    ReferenceNumber: "CASH-101",
                    ExternalReference: "36",
                    ServiceType: "flights",
                    Description: "Walk-in courier supplier",
                    SupplierName: "Quick Courier Co",
                    IsWalkIn: true),
                createdBy: normalUser.Id,
                idempotencyKey: Guid.NewGuid().ToString(),
                cancellationToken: CancellationToken.None);

            Assert.Null(response.SupplierId);
            Assert.True(response.IsWalkIn);
            Assert.Equal("Quick Courier Co", response.SupplierName);
            Assert.Equal("Approved", response.Status);
            Assert.Equal("Cash", response.PaymentMethod);

            var updatedCash = await db.Accounts.FirstAsync(a => a.Id == cash.Id);
            Assert.Equal(464.750m, updatedCash.CurrentBalance);

            var tx = await db.Transactions.FirstOrDefaultAsync();
            Assert.NotNull(tx);
            Assert.Null(tx!.SupplierId);
            Assert.Equal("Quick Courier Co", tx.SupplierName);
            Assert.Equal(35.250m, tx.Amount);

            var untouchedSupplier = await db.Suppliers.FirstAsync(s => s.Id == registeredSupplier.Id);
            Assert.Equal(200m, untouchedSupplier.Wallet);
        }

        [Fact]
        public async Task PostSupplierPayment_WalkInBankByNormalAccountant_ShouldAutoApproveAndDebitBank()
        {
            await using var db = CreateInMemoryDb();
            var (normalUser, _, bank, _) = await SeedBookingPayoutFixturesAsync(db);
            var service = CreateSettlementService(db);

            var response = await service.PostSupplierPaymentAsync(
                new CreateSupplierPaymentRequest(
                    SupplierId: null,
                    Amount: 120.000m,
                    PaymentMethod: "bank_transfer",
                    SourceAccountId: $"bank_{bank.Id}",
                    ReferenceNumber: "BNK-555",
                    ExternalReference: "36",
                    ServiceType: "flights",
                    Description: "One-off charter vendor",
                    SupplierName: "OneOff Vendor",
                    IsWalkIn: true),
                createdBy: normalUser.Id,
                idempotencyKey: Guid.NewGuid().ToString(),
                cancellationToken: CancellationToken.None);

            Assert.Null(response.SupplierId);
            Assert.True(response.IsWalkIn);
            Assert.Equal("Approved", response.Status);

            var updatedBank = await db.Banks.FirstAsync(b => b.Id == bank.Id);
            Assert.Equal(880.000m, updatedBank.CurrentBalance);
        }

        [Theory]
        [InlineData("credit", "bank_1", "Temp Vendor")]
        [InlineData("supplier_wallet", "bank_1", "Temp Vendor")]
        [InlineData("cash", null, "Temp Vendor")]
        [InlineData("cash", "account_1", "   ")]
        public async Task PostSupplierPayment_WalkInInvalidInput_ShouldThrowInvalidOperation(
            string paymentMethod,
            string? sourceAccountId,
            string supplierName)
        {
            await using var db = CreateInMemoryDb();
            var (normalUser, _, _, _) = await SeedBookingPayoutFixturesAsync(db);
            var service = CreateSettlementService(db);

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.PostSupplierPaymentAsync(
                new CreateSupplierPaymentRequest(
                    SupplierId: null,
                    Amount: 25m,
                    PaymentMethod: paymentMethod,
                    SourceAccountId: sourceAccountId,
                    ReferenceNumber: null,
                    ExternalReference: "36",
                    ServiceType: "flights",
                    Description: "Invalid walk-in test",
                    SupplierName: supplierName,
                    IsWalkIn: true),
                createdBy: normalUser.Id,
                idempotencyKey: Guid.NewGuid().ToString(),
                cancellationToken: CancellationToken.None));
        }

        [Fact]
        public async Task PostSupplierPaymentAsync_AutoApproveBooking_NotifiesSalesPortalOnlyAfterTransactionCommits()
        {
            await using var db = CreateInMemoryDb();
            var (normalUser, cash, _, supplier) = await SeedBookingPayoutFixturesAsync(db);
            var executor = new TrackingExecutor();
            var notificationsObservedOutsideTx = new List<bool>();
            var salesClient = TrackingSalesPortalProxy.Create(
                onNotifyApproved: () => notificationsObservedOutsideTx.Add(!executor.HasActiveTransaction));

            var service = CreateSettlementService(db, executor, salesClient);

            var response = await service.PostSupplierPaymentAsync(
                new CreateSupplierPaymentRequest(
                    SupplierId: supplier.Id,
                    Amount: 5.000m,
                    PaymentMethod: "cash",
                    SourceAccountId: $"account_{cash.Id}",
                    ReferenceNumber: "9555027",
                    ExternalReference: "11739",
                    ServiceType: "Visa",
                    Description: "Auto-approved visa payment",
                    SupplierName: supplier.Name,
                    IsWalkIn: false),
                createdBy: normalUser.Id,
                idempotencyKey: Guid.NewGuid().ToString(),
                cancellationToken: CancellationToken.None);

            Assert.Equal("Approved", response.Status);
            Assert.Single(notificationsObservedOutsideTx);
            Assert.True(notificationsObservedOutsideTx[0]);
            Assert.False(executor.HasActiveTransaction);
        }

        private static AccountsDbContext CreateInMemoryDb()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"SupplierPaymentTests_{Guid.NewGuid():N}")
                .Options;
            return new AccountsDbContext(options);
        }

        private static async Task<(AccountsUser normalUser, Account cash, Bank bank, Supplier supplier)> SeedBookingPayoutFixturesAsync(AccountsDbContext db)
        {
            var normalUser = new AccountsUser
            {
                Id = 2L,
                Name = "Regular Accountant",
                Email = "acc@texas.com",
                UserType = "Accounts",
                IsActive = true
            };
            var cash = new Account
            {
                Id = 1L,
                Name = "Petty Cash",
                Type = AccountType.Cash,
                IsActive = true
            };
            cash.InitializeBalance(500m);

            var bank = new Bank
            {
                Id = 1L,
                BankName = "NBB",
                AccountNumber = "001122",
                IsActive = true
            };
            bank.InitializeBalance(1000m);

            var supplier = new Supplier
            {
                Id = 1L,
                Name = "Air India",
                Code = "FC"
            };
            supplier.SetInitialWallet(200m);

            db.Users.Add(normalUser);
            db.Accounts.Add(cash);
            db.Banks.Add(bank);
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();

            return (normalUser, cash, bank, supplier);
        }

        private static SettlementService CreateSettlementService(
            AccountsDbContext db,
            ITransactionalExecutor? executor = null,
            ISalesPortalClient? salesClient = null)
        {
            executor ??= new DirectExecutor();
            salesClient ??= DefaultAsyncProxy<ISalesPortalClient>.Create();
            var docGen = new TestDocNoGenerator();
            var glPosting = DefaultAsyncProxy<IAccountingPostingService>.Create();
            var mapping = DefaultAsyncProxy<IAccountingMappingProvider>.Create();
            var ledgerNotif = DefaultAsyncProxy<ILedgerNotificationService>.Create();
            var walletNotif = DefaultAsyncProxy<IWalletNotificationService>.Create();
            var outstandingNotif = DefaultAsyncProxy<IOutstandingNotificationService>.Create();

            var approvalService = new SettlementApprovalService(
                db,
                executor,
                salesClient,
                glPosting,
                mapping,
                ledgerNotif,
                walletNotif,
                outstandingNotif);

            return new SettlementService(
                db,
                salesClient,
                docGen,
                approvalService,
                executor,
                new NoOpIdempotencyStore());
        }

        private sealed class DirectExecutor : ITransactionalExecutor
        {
            public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
                => action(cancellationToken);
        }

        private sealed class TestDocNoGenerator : IDocumentNumberGenerator
        {
            private int _seq = 1;
            public Task<string> GenerateDocumentNumberAsync(string prefix, string sequenceName, CancellationToken ct = default)
                => Task.FromResult($"{prefix}{Interlocked.Increment(ref _seq):D6}");
        }

        private sealed class NoOpIdempotencyStore : IIdempotencyRecoveryStore
        {
            public Task<IdempotencyRecord?> GetRecordAsync(string id, CancellationToken cancellationToken)
                => Task.FromResult<IdempotencyRecord?>(null);

            public Task CreatePendingRecordAsync(string id, string scope, string key, string requestHash, string payload, CancellationToken cancellationToken)
                => Task.CompletedTask;

            public Task CompleteRecordAsync(string id, int statusCode, string body, CancellationToken cancellationToken)
                => Task.CompletedTask;

            public Task RemovePendingRecordAsync(string id, CancellationToken cancellationToken)
                => Task.CompletedTask;
        }

        private sealed class TrackingExecutor : ITransactionalExecutor
        {
            private int _depth;
            public bool HasActiveTransaction => _depth > 0;

            public async Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
            {
                _depth++;
                try
                {
                    return await action(cancellationToken);
                }
                finally
                {
                    _depth--;
                }
            }
        }

        private class TrackingSalesPortalProxy : DefaultAsyncProxy<ISalesPortalClient>
        {
            private Action? _onNotifyApproved;

            public static ISalesPortalClient Create(Action onNotifyApproved)
            {
                var proxy = Create<ISalesPortalClient, TrackingSalesPortalProxy>();
                ((TrackingSalesPortalProxy)(object)proxy)._onNotifyApproved = onNotifyApproved;
                return proxy;
            }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                if (targetMethod?.Name == nameof(ISalesPortalClient.NotifySupplierPaymentApprovedAsync))
                {
                    _onNotifyApproved?.Invoke();
                    return Task.CompletedTask;
                }

                return base.Invoke(targetMethod, args);
            }
        }

        private class DefaultAsyncProxy<T> : DispatchProxy where T : class
        {
            public static T Create() => Create<T, DefaultAsyncProxy<T>>();

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                var returnType = targetMethod!.ReturnType;
                if (returnType == typeof(Task))
                {
                    return Task.CompletedTask;
                }
                if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    var resultType = returnType.GetGenericArguments()[0];
                    var defaultVal = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                    return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, new[] { defaultVal });
                }
                return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
            }
        }
    }
}
