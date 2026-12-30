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
    public class OperationsBankAndSupplierTests
    {
        private sealed class DirectExecutor : ITransactionalExecutor
        {
            public bool HasActiveTransaction => false;
            public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
                => action(cancellationToken);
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

        private sealed class StubDocNumberGen : IDocumentNumberGenerator
        {
            private int _seq = 1;
            public Task<string> GenerateDocumentNumberAsync(string prefix, string sequenceName, CancellationToken cancellationToken = default)
                => Task.FromResult($"{prefix}-{_seq++:D6}");
        }

        private static AccountsDbContext CreateDb()
        {
            var opts = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase("OpsBankSupplier_" + Guid.NewGuid().ToString("N"))
                .Options;
            return new AccountsDbContext(opts);
        }

        [Fact]
        public void Bank_ShowInOperationsPortal_DefaultsFalse_And_Supplier_IsActive_DefaultsTrue()
        {
            var bank = new Bank { BankName = "BBK", AccountNumber = "1234", CreatedBy = 1 };
            var supplier = new Supplier { Name = "VFS Partner", Code = "VFS-1" };

            Assert.False(bank.ShowInOperationsPortal);
            Assert.True(bank.IsActive);
            Assert.True(supplier.IsActive);
        }

        [Fact]
        public void SupplierPayment_ConvertToDirectBankPayment_ClearsSupplierId_AndSetsBankFields()
        {
            var payment = SupplierPayment.Create(
                supplierId: 42,
                amount: 13.000m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 5,
                externalReference: "49",
                serviceType: "Visa",
                description: "INITIAL PAYMENT",
                salesFeeRowKey: "row-1");

            payment.ConvertToDirectBankPayment(
                amount: 15.000m,
                sourceBankId: 7,
                supplierLabel: "Direct Bank - BBK",
                referenceNumber: "REF-49",
                description: "Direct Visa Fee",
                salesFeeRowKey: "row-1");

            Assert.True(payment.IsWalkIn);
            Assert.Null(payment.SupplierId);
            Assert.Equal("Direct Bank - BBK", payment.SupplierName);
            Assert.Equal(15.000m, payment.Amount);
            Assert.Equal(PaymentMethod.BankTransfer, payment.PaymentMethod);
            Assert.Equal("bank", payment.SourceType);
            Assert.Equal(7L, payment.SourceBankId);
            Assert.Null(payment.SourceAccountId);
        }

        [Fact]
        public async Task ApproveSupplierPaymentAsync_DirectBankWalkIn_DebitsBankImmediately_WithoutMutatingAnySupplierWallet()
        {
            await using var db = CreateDb();
            var bank = new Bank { BankName = "BBK Corporate", AccountNumber = "BH001", IsActive = true, ShowInOperationsPortal = true, CreatedBy = 1 };
            bank.InitializeBalance(100.000m);
            var unrelatedSupplier = new Supplier { Name = "Visa Supplier", Code = "VS-1", IsActive = true };
            unrelatedSupplier.SetInitialWallet(25.000m);

            db.Banks.Add(bank);
            db.Suppliers.Add(unrelatedSupplier);
            await db.SaveChangesAsync();

            var payment = SupplierPayment.Create(
                supplierId: null,
                amount: 13.000m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 1,
                sourceBankId: bank.Id,
                sourceAccountId: null,
                sourceType: "bank",
                referenceNumber: "GOV-49",
                externalReference: "49",
                serviceType: "Visa",
                description: "Direct Govt Fee",
                correlationId: Guid.NewGuid().ToString(),
                initialStatus: FinancialTransactionStatus.Pending,
                salesFeeRowKey: "row-49",
                isWalkIn: true,
                supplierName: "Direct Bank - BBK Corporate");
            db.SupplierPayments.Add(payment);
            await db.SaveChangesAsync();

            var approvalService = new SettlementApprovalService(
                db,
                new DirectExecutor(),
                new FakeSalesPortalClient(),
                TestAsyncProxy<IAccountingPostingService>.Create(),
                TestAsyncProxy<IAccountingMappingProvider>.Create(),
                TestAsyncProxy<ILedgerNotificationService>.Create(),
                TestAsyncProxy<IWalletNotificationService>.Create(),
                TestAsyncProxy<IOutstandingNotificationService>.Create());

            var res = await approvalService.ApproveSupplierPaymentAsync(payment.Id, approvedBy: 1, clientRowVersion: null, notifySalesPortal: false, CancellationToken.None);

            Assert.Equal("approved", res.Status, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(87.000m, bank.CurrentBalance);
            Assert.Equal(25.000m, unrelatedSupplier.Wallet);

            var tx = await db.Transactions.FirstOrDefaultAsync();
            Assert.NotNull(tx);
            Assert.Equal(FinancialTransactionType.Outgoing, tx!.TransactionType);
            Assert.Equal(FinancialTransactionStatus.Approved, tx.Status);
            Assert.Equal(bank.Id, tx.SourceBankId);
            Assert.Equal(87.000m, tx.BalanceAfter);
        }

        [Fact]
        public async Task ApproveSupplierPaymentAsync_DirectBankWalkIn_ThrowsWhenInsufficientBankBalance()
        {
            await using var db = CreateDb();
            var bank = new Bank { BankName = "Low Balance Bank", AccountNumber = "BH002", IsActive = true, ShowInOperationsPortal = true, CreatedBy = 1 };
            bank.InitializeBalance(5.000m);
            db.Banks.Add(bank);

            var payment = SupplierPayment.Create(
                supplierId: null,
                amount: 13.000m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 1,
                sourceBankId: bank.Id,
                sourceType: "bank",
                referenceNumber: "GOV-50",
                externalReference: "50",
                serviceType: "Visa",
                description: "Direct Govt Fee",
                initialStatus: FinancialTransactionStatus.Pending,
                isWalkIn: true,
                supplierName: "Direct Bank - Low Balance Bank");
            db.SupplierPayments.Add(payment);
            await db.SaveChangesAsync();

            var approvalService = new SettlementApprovalService(
                db,
                new DirectExecutor(),
                new FakeSalesPortalClient(),
                TestAsyncProxy<IAccountingPostingService>.Create(),
                TestAsyncProxy<IAccountingMappingProvider>.Create(),
                TestAsyncProxy<ILedgerNotificationService>.Create(),
                TestAsyncProxy<IWalletNotificationService>.Create(),
                TestAsyncProxy<IOutstandingNotificationService>.Create());

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                approvalService.ApproveSupplierPaymentAsync(payment.Id, approvedBy: 1, clientRowVersion: null, notifySalesPortal: false, CancellationToken.None));

            Assert.Contains("Insufficient balance", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(5.000m, bank.CurrentBalance);
            Assert.Equal(FinancialTransactionStatus.Pending, payment.Status);
        }

        [Fact]
        public async Task PostSupplierPaymentAsync_RejectsInactiveSupplier()
        {
            await using var db = CreateDb();
            var user = new AccountsUser { Name = "Master", Email = "m@texas.bh", UserType = "master_accountant", PasswordHash = "x" };
            var supplier = new Supplier { Name = "Old Inactive Supplier", Code = "OLD-1", IsActive = false, IsVerified = true };
            db.Users.Add(user);
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();

            var approvalService = new SettlementApprovalService(
                db,
                new DirectExecutor(),
                new FakeSalesPortalClient(),
                TestAsyncProxy<IAccountingPostingService>.Create(),
                TestAsyncProxy<IAccountingMappingProvider>.Create(),
                TestAsyncProxy<ILedgerNotificationService>.Create(),
                TestAsyncProxy<IWalletNotificationService>.Create(),
                TestAsyncProxy<IOutstandingNotificationService>.Create());

            var settlementService = new SettlementService(
                db,
                new FakeSalesPortalClient(),
                new StubDocNumberGen(),
                approvalService,
                new DirectExecutor(),
                TestAsyncProxy<IIdempotencyRecoveryStore>.Create());

            var request = new CreateSupplierPaymentRequest(
                SupplierId: supplier.Id,
                Amount: 10.000m,
                PaymentMethod: "Wallet",
                SourceAccountId: null,
                ReferenceNumber: null,
                ExternalReference: null,
                ServiceType: "Visa",
                Description: "Test");

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                settlementService.PostSupplierPaymentAsync(request, user.Id, "idem-inactive-1", CancellationToken.None));

            Assert.Contains("inactive", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
