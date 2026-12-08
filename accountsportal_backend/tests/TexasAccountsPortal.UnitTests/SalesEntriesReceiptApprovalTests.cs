using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.PurchaseReturns;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Contracts.SalesReturns;
using TexasAccountsPortal.Contracts.SupplierPayments;
using TexasAccountsPortal.Contracts.Transactions;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class SalesEntriesReceiptApprovalTests
    {
        private sealed class RecordingPostingService : IFinancialPostingService
        {
            public List<(CreateIncomingTransactionRequest Request, long CreatedBy, string IdempotencyKey, ReceiptOrigin Origin)> IncomingCalls { get; } = new();

            public Task<TransactionResponse> PostIncomingTransactionAsync(
                CreateIncomingTransactionRequest request,
                long createdBy,
                string idempotencyKey,
                ReceiptOrigin receiptOrigin,
                CancellationToken cancellationToken)
            {
                IncomingCalls.Add((request, createdBy, idempotencyKey, receiptOrigin));
                return Task.FromResult(new TransactionResponse(
                    Id: IncomingCalls.Count,
                    TransactionType: "Incoming",
                    SourceAccountId: null,
                    DestinationAccountId: request.DestinationAccountId,
                    SourceBankId: null,
                    DestinationBankId: request.DestinationBankId,
                    Amount: request.Amount,
                    BalanceAfter: request.Amount,
                    PaymentMethod: request.PaymentMethod,
                    ReferenceType: request.ReferenceType,
                    ReferenceId: request.ReferenceId,
                    Description: request.Description,
                    Status: "Approved",
                    ApprovedBy: createdBy,
                    ApprovedAt: DateTime.UtcNow,
                    RejectedBy: null,
                    RejectedAt: null,
                    ReturnReason: null,
                    SupplierId: null,
                    SupplierName: null,
                    ExpenseHeaderId: null,
                    CreatedBy: createdBy,
                    CreatedAt: DateTime.UtcNow
                ));
            }

            public Task<TransactionResponse> PostOutgoingTransactionAsync(CreateOutgoingTransactionRequest request, long createdBy, string idempotencyKey, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<TransactionResponse> PostContraTransactionAsync(CreateContraTransactionRequest request, long createdBy, string idempotencyKey, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<TransactionResponse> ApproveTransactionAsync(long transactionId, long approvedBy, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<TransactionResponse> RejectTransactionAsync(long transactionId, long rejectedBy, string? reason, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<decimal> PostBalanceCorrectionAsync(long accountId, decimal adjustmentAmount, string reason, long editedBy, string idempotencyKey, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<SupplierPaymentResponse> PostSupplierPaymentAsync(CreateSupplierPaymentRequest request, long createdBy, string idempotencyKey, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<SupplierPaymentResponse> ApproveSupplierPaymentAsync(long paymentId, long approvedBy, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<SupplierPaymentResponse> RejectSupplierPaymentAsync(long paymentId, long rejectedBy, string? reason, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<PurchaseReturnResponse> PostPurchaseReturnAsync(CreatePurchaseReturnRequest request, long createdBy, string idempotencyKey, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<PurchaseReturnResponse> ApprovePurchaseReturnAsync(long returnId, long approvedBy, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<PurchaseReturnResponse> RejectPurchaseReturnAsync(long returnId, long rejectedBy, string? reason, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<SalesReturnResponse> PostSalesReturnAsync(CreateSalesReturnRequest request, long createdBy, string idempotencyKey, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<SalesReturnResponse> ApproveSalesReturnAsync(long returnId, long approvedBy, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<SalesReturnResponse> RejectSalesReturnAsync(long returnId, long rejectedBy, string? reason, CancellationToken cancellationToken) => throw new NotImplementedException();
        }

        private sealed class NoOpReceiptNotificationService : IReceiptNotificationService
        {
            public Task PublishReceiptChangedAsync(
                string referenceType,
                string referenceId,
                long? headId = null,
                long? agentId = null,
                long? supplierId = null,
                bool includeApprovalQueue = true,
                bool includeGlobalList = true,
                CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private sealed class ApprovalTestSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
        {
            public ReceiptDetailResponse? RemoteReceipt { get; set; }
            public List<(long ReceiptId, string Status, string? PaymentReference, string? BankName, long? BankId)> SyncCalls { get; } = new();

            Task<ReceiptDetailResponse?> ISalesPortalClient.GetReceiptByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(RemoteReceipt != null && RemoteReceipt.Id == id ? RemoteReceipt : null);

            Task ISalesPortalClient.UpdateReceiptStatusDirectAsync(long receiptId, string status, string? paymentReference, string? bankName, CancellationToken cancellationToken)
            {
                SyncCalls.Add((receiptId, status, paymentReference, bankName, null));
                return Task.CompletedTask;
            }

            Task ISalesPortalClient.UpdateReceiptStatusDirectAsync(long receiptId, string status, string? paymentReference, string? bankName, long? bankId, CancellationToken cancellationToken)
            {
                SyncCalls.Add((receiptId, status, paymentReference, bankName, bankId));
                return Task.CompletedTask;
            }
        }

        private static (SalesEntriesService Service, TestDbContextFactory DbFactory, RecordingPostingService Posting, ApprovalTestSalesPortalClient SalesClient) CreateSut()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"ReceiptApprovalTests_{Guid.NewGuid()}")
                .Options;
            var dbFactory = new TestDbContextFactory(options);

            using (var db = dbFactory.CreateDbContext())
            {
                db.Accounts.Add(new Account { Id = 1, Name = "Main Cash Drawer", Type = AccountType.Cash, IsActive = true, Balance = 100m });
                db.Banks.Add(new Bank { Id = 1, BankName = "First Bank", AccountNumber = "111", IsActive = true, Balance = 200m });
                db.Banks.Add(new Bank { Id = 2, BankName = "Second Selected Bank", AccountNumber = "222", IsActive = true, Balance = 300m });
                db.Agents.Add(new Agent { Id = 10, FirstName = "Global", LastName = "Agency", SalesmanId = 5, PhoneNo = "+97300000001" });
                db.SaveChanges();
            }

            var posting = new RecordingPostingService();
            var spClient = new ApprovalTestSalesPortalClient();
            var service = new SalesEntriesService(dbFactory, spClient, posting, new NoOpReceiptNotificationService(), null!);
            return (service, dbFactory, posting, spClient);
        }

        [Fact]
        public async Task UpdateReceiptPaymentStatusAsync_OnlineReceiptWithoutBankOrCashSelection_ThrowsInsteadOfAutoPickingBank()
        {
            var (service, _, posting, spClient) = CreateSut();
            spClient.RemoteReceipt = new ReceiptDetailResponse(
                Id: 501,
                ReceiptId: "TXSRCPT000501",
                HeadName: "Walk-in Customer",
                ClientType: "customer",
                AgentName: null,
                Service: "wallet_deposit",
                Amount: 120m,
                PaymentMode: "online",
                Status: "pending",
                CreatedAt: DateTime.UtcNow,
                Narration: "Deposit",
                HeadId: 44,
                BookingId: null,
                BankId: null,
                BankName: null,
                PaymentProof: null,
                PaymentReference: null
            );

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.UpdateReceiptPaymentStatusAsync(501, "success", approvedByUserId: 2, cashAccountId: null, bankId: null, referenceId: "REF-501"));

            Assert.Empty(posting.IncomingCalls);
            Assert.Empty(spClient.SyncCalls);
        }

        [Fact]
        public async Task UpdateReceiptPaymentStatusAsync_WhenBankSelected_CreditsSelectedBankAndSyncsBankNameAndId()
        {
            var (service, _, posting, spClient) = CreateSut();
            spClient.RemoteReceipt = new ReceiptDetailResponse(
                Id: 502,
                ReceiptId: "TXSRCPT000502",
                HeadName: "Customer B",
                ClientType: "customer",
                AgentName: null,
                Service: "wallet_deposit",
                Amount: 250m,
                PaymentMode: "online",
                Status: "pending",
                CreatedAt: DateTime.UtcNow,
                Narration: "Online transfer",
                HeadId: 45,
                BookingId: null,
                BankId: null,
                BankName: null,
                PaymentProof: null,
                PaymentReference: null
            );

            await service.UpdateReceiptPaymentStatusAsync(502, "success", approvedByUserId: 2, cashAccountId: null, bankId: 2, referenceId: "TXN-BANK-2");

            var call = Assert.Single(posting.IncomingCalls);
            Assert.Null(call.Request.DestinationAccountId);
            Assert.Equal(2, call.Request.DestinationBankId);
            Assert.Equal("bank", call.Request.PaymentMethod);
            Assert.Equal("TXN-BANK-2", call.Request.ReferenceId);

            var sync = Assert.Single(spClient.SyncCalls);
            Assert.Equal(502, sync.ReceiptId);
            Assert.Equal("success", sync.Status);
            Assert.Equal("TXN-BANK-2", sync.PaymentReference);
            Assert.Equal("Second Selected Bank", sync.BankName);
            Assert.Equal(2, sync.BankId);
        }

        [Fact]
        public async Task CreateReceiptAsync_GeneralReceipt_IsAutoPostedImmediately()
        {
            var (service, dbFactory, posting, _) = CreateSut();

            var created = await service.CreateReceiptAsync(new CreateAccountsReceiptRequest(
                DestinationType: "account",
                DestinationAccountId: 1,
                DestinationBankId: null,
                Amount: 85.500m,
                ClientType: "general",
                HeadId: null,
                AgentName: null,
                Description: "Office cash received",
                ReferenceId: "ACC-GEN-101"
            ), currentUserId: 3);

            Assert.Equal("success", created.Status);

            var postedCall = Assert.Single(posting.IncomingCalls);
            Assert.Equal(1, postedCall.Request.DestinationAccountId);
            Assert.Null(postedCall.Request.DestinationBankId);
            Assert.Equal("cash", postedCall.Request.PaymentMethod);
            Assert.Equal(85.500m, postedCall.Request.Amount);
            Assert.Equal(ReceiptOrigin.General, postedCall.Origin);

            using var db = dbFactory.CreateDbContext();
            var saved = await db.AccountsReceipts.FindAsync(created.Id);
            Assert.NotNull(saved);
            Assert.Equal("success", saved!.Status);
            Assert.Equal("Synced", saved.SyncStatus);
        }

        [Fact]
        public async Task UpdateAccountsReceiptStatusAsync_PendingGeneralReceipt_ApproveMovesToBankAndRejectSkipsPosting()
        {
            var (service, dbFactory, posting, _) = CreateSut();

            long pendingId;
            long rejectId;
            using (var db = dbFactory.CreateDbContext())
            {
                var r1 = new AccountsReceipt
                {
                    ReceiptNumber = "TXS-ARCPT-PEND-1",
                    ReferenceId = "PEND-101",
                    DestinationType = "account",
                    DestinationAccountId = 1,
                    Amount = 150m,
                    ClientType = "general",
                    ReceiptCategory = ReceiptCategory.General,
                    Status = "pending",
                    SyncStatus = "Synced"
                };
                var r2 = new AccountsReceipt
                {
                    ReceiptNumber = "TXS-ARCPT-PEND-2",
                    ReferenceId = "PEND-202",
                    DestinationType = "bank",
                    DestinationBankId = 1,
                    Amount = 400m,
                    ClientType = "general",
                    ReceiptCategory = ReceiptCategory.General,
                    Status = "pending",
                    SyncStatus = "Synced"
                };
                db.AccountsReceipts.AddRange(r1, r2);
                await db.SaveChangesAsync();
                pendingId = r1.Id;
                rejectId = r2.Id;
            }

            await service.UpdateAccountsReceiptStatusAsync(
                accountsReceiptId: pendingId,
                status: "success",
                reviewedByUserId: 1,
                cashAccountId: null,
                bankId: 2,
                referenceId: "PEND-101-BANK"
            );

            await service.UpdateAccountsReceiptStatusAsync(
                accountsReceiptId: rejectId,
                status: "rejected",
                reviewedByUserId: 1,
                reason: "Invalid transfer slip"
            );

            var postedCall = Assert.Single(posting.IncomingCalls);
            Assert.Equal(2, postedCall.Request.DestinationBankId);
            Assert.Equal(150m, postedCall.Request.Amount);

            using (var db = dbFactory.CreateDbContext())
            {
                var approved = await db.AccountsReceipts.FindAsync(pendingId);
                Assert.Equal("success", approved!.Status);
                Assert.Equal(2, approved.DestinationBankId);
                Assert.Equal("PEND-101-BANK", approved.ReferenceId);

                var rejected = await db.AccountsReceipts.FindAsync(rejectId);
                Assert.Equal("rejected", rejected!.Status);
                Assert.Equal("Invalid transfer slip", rejected.FailureReason);
            }
        }

        [Fact]
        public async Task CreateReceiptAsync_AgentSalesReceipt_IsAutoApprovedImmediately()
        {
            var (service, dbFactory, posting, _) = CreateSut();

            var created = await service.CreateReceiptAsync(new CreateAccountsReceiptRequest(
                DestinationType: "bank",
                DestinationAccountId: null,
                DestinationBankId: 2,
                Amount: 400m,
                ClientType: "agent",
                HeadId: null,
                AgentName: "Global Agency",
                Description: "Agent top-up",
                ReferenceId: "ACC-AGT-303",
                AgentId: 10
            ), currentUserId: 3);

            Assert.Equal("success", created.Status);

            var postedCall = Assert.Single(posting.IncomingCalls);
            Assert.Equal(2, postedCall.Request.DestinationBankId);
            Assert.Equal("Agent", postedCall.Request.RecipientType);
            Assert.Equal(10, postedCall.Request.RecipientId);
            Assert.Equal(ReceiptOrigin.ClientWallet, postedCall.Origin);

            using var db = dbFactory.CreateDbContext();
            var saved = await db.AccountsReceipts.FindAsync(created.Id);
            Assert.NotNull(saved);
            Assert.Equal("success", saved!.Status);
        }
    }
}
