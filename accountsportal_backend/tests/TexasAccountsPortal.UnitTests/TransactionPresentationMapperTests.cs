using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Staff;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class TransactionPresentationMapperTests
    {
        [Fact]
        public async Task NormalizeDescription_ConvertsRawServiceSlugsAndHashesCorrectly()
        {
            // Arrange
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            using var dbContext = new AccountsDbContext(options);

            var mapper = new TransactionPresentationMapper(dbContext);

            var tx1 = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                50.000m,
                PaymentMethod.Cash,
                createdBy: 1,
                description: "Payment approved for flights #48"
            );

            var tx2 = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                150.000m,
                PaymentMethod.Bank,
                createdBy: 1,
                description: "Payment approved for hotels #15"
            );

            var tx3 = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                25.000m,
                PaymentMethod.Credit,
                createdBy: 1,
                description: "Payment approved for visa #12 and # TXSTRN000107"
            );

            // Act
            var res1 = await mapper.MapToResponseAsync(tx1);
            var res2 = await mapper.MapToResponseAsync(tx2);
            var res3 = await mapper.MapToResponseAsync(tx3);

            // Assert
            Assert.Equal("Payment approved for Flight Booking #48", res1.DisplayDescription);
            Assert.Equal("Payment approved for Hotel Booking #15", res2.DisplayDescription);
            Assert.Equal("Payment approved for Visa Application #12 and TXSTRN000107", res3.DisplayDescription);
        }

        [Fact]
        public async Task AccountName_And_Narrative_AreFormattedInTitleCase()
        {
            // Arrange
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            using var dbContext = new AccountsDbContext(options);
            
            var account = new Account { Name = "company cash", Type = AccountType.Cash, LedgerType = LedgerType.Asset };
            dbContext.Accounts.Add(account);
            await dbContext.SaveChangesAsync();

            var mapper = new TransactionPresentationMapper(dbContext);

            var tx = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                50.000m,
                PaymentMethod.Cash,
                createdBy: 1,
                destinationAccountId: account.Id,
                description: "Payment approved for flights #48"
            );

            // Act
            var res = await mapper.MapToResponseAsync(tx);

            // Assert
            Assert.Equal("Company Cash", res.DestinationAccountName);
            Assert.Contains("Company Cash", res.DisplayNarrative);
            Assert.Contains("Cash", res.PaymentMethodName);
            Assert.Contains("Flight Booking #48", res.DisplayNarrative);
        }

        [Fact]
        public async Task MapToResponseAsync_VisaApplicationWithResolvedDocumentNumber_FormatsDescriptionAndReferenceDisplayName()
        {
            // Arrange
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            using var dbContext = new AccountsDbContext(options);

            var fakeClient = new FakeSalesPortalClient();
            var resolver = new TransactionReferenceResolver(fakeClient);
            var mapper = new TransactionPresentationMapper(dbContext, fakeClient, null, resolver);

            var tx = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                50.000m,
                PaymentMethod.Cash,
                createdBy: 1,
                referenceType: TransactionReferenceType.Visa,
                referenceId: "21",
                description: "Payment approved for Visa Application #21"
            );

            // Act
            var res = await mapper.MapToResponseAsync(tx);

            // Assert
            Assert.Equal("Payment approved for Visa Application TXSVISA000021", res.DisplayDescription);
            Assert.Equal("VISA TXSVISA000021", res.ReferenceDisplayName);
            Assert.Contains("(Payment approved for Visa Application TXSVISA000021)", res.DisplayNarrative);
        }

        [Fact]
        public async Task MapToResponsesAsync_ExternalOpsSyncedPayment_UsesOperationalUserInsteadOfCollidingAccountsUser()
        {
            // Arrange
            TransactionPresentationMapper.ExternalOpsUsersCache.Clear();
            TransactionPresentationMapper.ExternalUsersCache.Clear();

            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            using var dbContext = new AccountsDbContext(options);

            dbContext.Users.AddRange(
                new AccountsUser { Id = 5, Name = "BASHEER", Email = "basheer@texas.com", PasswordHash = "hash", UserType = "Accounts", IsActive = true },
                new AccountsUser { Id = 8, Name = "ASHKAR K", Email = "ashkar@texas.com", PasswordHash = "hash", UserType = "Accounts", IsActive = true }
            );
            var supplier = new Supplier
            {
                Id = 10,
                Name = "STC - BH NPRA",
                Code = "STC",
                IsVerified = true
            };
            dbContext.Suppliers.Add(supplier);

            var syncedPayment = SupplierPayment.Create(
                supplierId: supplier.Id,
                amount: 5.000m,
                paymentMethod: PaymentMethod.Cash,
                requestedByUserId: 5, // Operations user #5 (SANDRA RAJ), collides with Accounts #5 (BASHEER)
                referenceNumber: "REF-1",
                externalReference: "226753",
                serviceType: "Visa",
                description: "Paid 5.000 BHD to STC - BH NPRA",
                correlationId: Guid.NewGuid().ToString(),
                initialStatus: FinancialTransactionStatus.Pending,
                salesFeeRowKey: "fee_row_123"
            );
            syncedPayment.Approve(8);
            dbContext.SupplierPayments.Add(syncedPayment);
            await dbContext.SaveChangesAsync();

            var opsSyncedTx = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                5.000m,
                PaymentMethod.Cash,
                createdBy: 5,
                referenceType: TransactionReferenceType.Visa,
                referenceId: "226753",
                description: "Paid 5.000 BHD to STC - BH NPRA",
                supplierId: supplier.Id,
                supplierName: supplier.Name
            );
            opsSyncedTx.Approve(8);

            var accountsOwnTx = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                12.000m,
                PaymentMethod.Cash,
                createdBy: 5,
                description: "Cash Drawer Expense by Basheer"
            );
            accountsOwnTx.Approve(8);

            dbContext.Transactions.AddRange(opsSyncedTx, accountsOwnTx);
            await dbContext.SaveChangesAsync();

            var fakeOpsClient = new FakeOperationalPortalClient(new[]
            {
                new OperationalUserResponse(5, "SANDRA RAJ", "sandra@texas.com", "Operations", true, new List<string>(), null, null, DateTime.UtcNow, null)
            });

            var mapper = new TransactionPresentationMapper(dbContext, null, fakeOpsClient, null);

            // Act
            var responses = await mapper.MapToResponsesAsync(new[] { opsSyncedTx, accountsOwnTx });

            // Assert
            var syncedRes = Assert.Single(responses, r => r.Id == opsSyncedTx.Id);
            Assert.Equal("SANDRA RAJ", syncedRes.CreatedByName);
            Assert.Equal("ASHKAR K", syncedRes.ApprovedByName);

            var accountsRes = Assert.Single(responses, r => r.Id == accountsOwnTx.Id);
            Assert.Equal("BASHEER", accountsRes.CreatedByName);
        }

        [Fact]
        public async Task MapToResponsesAsync_ExternalOpsSyncedPayment_WhenOpsClientUnavailable_FallsBackToOperatorLabelNeverAccountsUser()
        {
            // Arrange
            TransactionPresentationMapper.ExternalOpsUsersCache.Clear();
            TransactionPresentationMapper.ExternalUsersCache.Clear();

            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            using var dbContext = new AccountsDbContext(options);

            dbContext.Users.Add(
                new AccountsUser { Id = 5, Name = "BASHEER", Email = "basheer@texas.com", PasswordHash = "hash", UserType = "Accounts", IsActive = true }
            );
            var syncedPayment = SupplierPayment.Create(
                supplierId: 10,
                amount: 5.000m,
                paymentMethod: PaymentMethod.BankTransfer,
                requestedByUserId: 5,
                referenceNumber: null,
                externalReference: "999",
                serviceType: "Visa",
                description: "INITIAL PAYMENT",
                correlationId: Guid.NewGuid().ToString(),
                initialStatus: FinancialTransactionStatus.Approved,
                salesFeeRowKey: "uuid-999"
            );
            dbContext.SupplierPayments.Add(syncedPayment);
            await dbContext.SaveChangesAsync();

            var tx = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                5.000m,
                PaymentMethod.BankTransfer,
                createdBy: 5,
                referenceType: TransactionReferenceType.Visa,
                referenceId: "999",
                description: "INITIAL PAYMENT",
                supplierId: 10,
                supplierName: "STC"
            );

            var mapper = new TransactionPresentationMapper(dbContext, null, null, null);

            // Act
            var res = await mapper.MapToResponseAsync(tx);

            // Assert
            Assert.Equal("Operator #5", res.CreatedByName);
            Assert.NotEqual("BASHEER", res.CreatedByName);
        }

        private sealed class FakeOperationalPortalClient : IOperationalPortalClient
        {
            private readonly IEnumerable<OperationalUserResponse> _users;

            public FakeOperationalPortalClient(IEnumerable<OperationalUserResponse> users)
            {
                _users = users;
            }

            public Task SyncStaffAsync(string name, string email, string? password, string userType, List<string>? permissions, bool isActive, CancellationToken ct) => Task.CompletedTask;
            public Task<IEnumerable<OperationalUserResponse>> GetOperationalUsersAsync(CancellationToken ct) => Task.FromResult(_users);
            public Task ToggleOperationalUserStatusAsync(long id, bool isActive, CancellationToken ct) => Task.CompletedTask;
            public Task ResetOperationalUserPasswordAsync(long id, string newPassword, CancellationToken ct) => Task.CompletedTask;
            public Task UpdateOperationalUserEmailAsync(long id, string newEmail, CancellationToken ct) => Task.CompletedTask;
            public Task<IEnumerable<WorkloadLimitResponse>> GetWorkloadLimitsAsync(CancellationToken ct) => Task.FromResult<IEnumerable<WorkloadLimitResponse>>(Array.Empty<WorkloadLimitResponse>());
            public Task UpdateWorkloadLimitsAsync(UpdateWorkloadLimitsBatchRequest request, CancellationToken ct) => Task.CompletedTask;
        }
    }
}
