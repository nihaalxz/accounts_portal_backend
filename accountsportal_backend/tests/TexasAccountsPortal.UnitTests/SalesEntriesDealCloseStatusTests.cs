using System;
using System.Collections.Generic;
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
    public class SalesEntriesDealCloseStatusTests
    {
        private sealed class NoOpPostingService : IFinancialPostingService
        {
            public Task<TransactionResponse> PostIncomingTransactionAsync(CreateIncomingTransactionRequest request, long createdBy, string idempotencyKey, ReceiptOrigin receiptOrigin, CancellationToken cancellationToken) => throw new NotImplementedException();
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
            public Task PublishReceiptChangedAsync(string referenceType, string referenceId, long? headId = null, long? agentId = null, long? supplierId = null, bool includeApprovalQueue = true, bool includeGlobalList = true, CancellationToken cancellationToken = default)
                => Task.CompletedTask;
        }

        private sealed class DealCloseRecordingSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
        {
            public VisaApplicationDetailResponse? RemoteVisa { get; set; }
            public List<VisaApplicationSummaryResponse> RemoteVisaList { get; set; } = new();
            public List<(string ServiceType, long Id, string Status, string? TargetProcessingStatus)> Calls { get; } = new();
            public List<(long Id, long ProcessedBy)> OperatorCompleteCalls { get; } = new();

            Task<PagedResponse<VisaApplicationSummaryResponse>> ISalesPortalClient.GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate, DateTime? endDate, CancellationToken ct)
                => Task.FromResult(PagedResponse<VisaApplicationSummaryResponse>.Create(RemoteVisaList, RemoteVisaList.Count, page, pageSize));

            Task<VisaApplicationDetailResponse?> ISalesPortalClient.GetVisaApplicationByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(RemoteVisa != null && RemoteVisa.Id == id ? RemoteVisa : null);

            Task<OperatorCompleteVisaWorkResult> ISalesPortalClient.CompleteOperatorVisaWorkAsync(long id, long processedBy, CancellationToken cancellationToken)
            {
                OperatorCompleteCalls.Add((id, processedBy));
                return Task.FromResult(new OperatorCompleteVisaWorkResult(true, id, $"TXSVISA-{id}", "Operator Work Complete", 5m, "Completed"));
            }

            Task ISalesPortalClient.UpdateBookingProcessingStatusAsync(string serviceType, long id, string status, CancellationToken cancellationToken)
            {
                Calls.Add((serviceType, id, status, null));
                return Task.CompletedTask;
            }

            Task ISalesPortalClient.UpdateBookingProcessingStatusAsync(string serviceType, long id, string status, string? targetProcessingStatus, CancellationToken cancellationToken)
            {
                Calls.Add((serviceType, id, status, targetProcessingStatus));
                return Task.CompletedTask;
            }
        }

        private static (SalesEntriesService Service, TestDbContextFactory DbFactory, DealCloseRecordingSalesPortalClient SalesClient) CreateSut()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"DealCloseTests_{Guid.NewGuid()}")
                .Options;
            var dbFactory = new TestDbContextFactory(options);

            using (var db = dbFactory.CreateDbContext())
            {
                db.VisaCountries.AddRange(
                    new VisaCountry { Id = 1, Name = "BAHRAIN", Code = "BH", IsActive = true, HandledByOperations = true },
                    new VisaCountry { Id = 3, Name = "QATAR", Code = "QA", IsActive = true, HandledByOperations = false }
                );
                db.SaveChanges();
            }

            var spClient = new DealCloseRecordingSalesPortalClient();
            var service = new SalesEntriesService(dbFactory, spClient, new NoOpPostingService(), new NoOpReceiptNotificationService(), null!);
            return (service, dbFactory, spClient);
        }

        private static VisaApplicationDetailResponse MakeVisaDetail(long id, long countryId, string countryName, bool isDealClosed = false, string processingStatus = "Pending")
            => new(
                Id: id,
                UserId: 10,
                CountryId: countryId,
                VisaPackId: 1,
                VisaPackName: "Visit Visa",
                ClientType: "customer",
                Agent: null,
                AgentId: null,
                HeadId: 1,
                HeadName: "Customer",
                ProcessingStatus: processingStatus,
                PaymentStatus: "success",
                VisaDocument: null,
                ApprovalNote: null,
                RejectionDocument: null,
                RejectionNote: null,
                RefundNote: null,
                PayableAmount: 50m,
                ExpectedSupplierCost: 0m,
                Profit: 0m,
                SupplierId: null,
                SupplierName: null,
                RejectionFee: 0m,
                PaymentProof: null,
                CreatedAt: DateTime.UtcNow,
                UpdatedAt: null,
                Applicants: new List<VisaApplicantResponse>(),
                DocumentNumber: $"TXSVISA-{id}",
                IsDealClosed: isDealClosed,
                OperationClosed: false,
                CountryName: countryName,
                Country: countryName
            );

        [Theory]
        [InlineData("flights", "success")]
        [InlineData("hotels", "completed")]
        [InlineData("vfs", "completed")]
        [InlineData("holiday-packages", "completed")]
        [InlineData("transport", "completed")]
        [InlineData("other-services", "completed")]
        public async Task UpdateBookingProcessingStatusAsync_NonVisaDealClose_ResolvesExpectedTargetStatus(string serviceType, string expectedTarget)
        {
            var (service, _, spClient) = CreateSut();

            await service.UpdateBookingProcessingStatusAsync(serviceType, 42, "deal_closed", userId: 1, isMasterAccountant: false, CancellationToken.None);

            var call = Assert.Single(spClient.Calls);
            Assert.Equal("deal_closed", call.Status);
            Assert.Equal(expectedTarget, call.TargetProcessingStatus);
        }

        [Fact]
        public async Task UpdateBookingProcessingStatusAsync_VisaHandledByOperations_LeavesTargetStatusNull()
        {
            var (service, _, spClient) = CreateSut();
            spClient.RemoteVisa = MakeVisaDetail(101, countryId: 1, countryName: "BAHRAIN");

            await service.UpdateBookingProcessingStatusAsync("visa", 101, "deal_closed", userId: 1, isMasterAccountant: false, CancellationToken.None);

            var call = Assert.Single(spClient.Calls);
            Assert.Equal("deal_closed", call.Status);
            Assert.Null(call.TargetProcessingStatus);
        }

        [Fact]
        public async Task UpdateBookingProcessingStatusAsync_VisaNotHandledByOperations_SetsTargetStatusApproved()
        {
            var (service, _, spClient) = CreateSut();
            spClient.RemoteVisa = MakeVisaDetail(102, countryId: 3, countryName: "QATAR");

            await service.UpdateBookingProcessingStatusAsync("visa", 102, "deal_closed", userId: 1, isMasterAccountant: false, CancellationToken.None);

            var call = Assert.Single(spClient.Calls);
            Assert.Equal("deal_closed", call.Status);
            Assert.Equal("approved", call.TargetProcessingStatus);
        }

        [Fact]
        public async Task UpdateBookingProcessingStatusAsync_DynamicFlagToggle_ChangesTargetStatusImmediately()
        {
            var (service, dbFactory, spClient) = CreateSut();
            spClient.RemoteVisa = MakeVisaDetail(103, countryId: 3, countryName: "QATAR");

            // Flip QATAR to HandledByOperations = true dynamically
            using (var db = dbFactory.CreateDbContext())
            {
                var qatar = await db.VisaCountries.FindAsync(3L);
                qatar!.HandledByOperations = true;
                await db.SaveChangesAsync();
            }

            await service.UpdateBookingProcessingStatusAsync("visa", 103, "deal_closed", userId: 1, isMasterAccountant: false, CancellationToken.None);

            var call = Assert.Single(spClient.Calls);
            Assert.Null(call.TargetProcessingStatus);
        }

        [Fact]
        public async Task UpdateBookingProcessingStatusAsync_UnlockDeal_DoesNotSendTargetProcessingStatus()
        {
            var (service, _, spClient) = CreateSut();

            await service.UpdateBookingProcessingStatusAsync("flights", 42, "unlocked", userId: 1, isMasterAccountant: true, CancellationToken.None);

            var call = Assert.Single(spClient.Calls);
            Assert.Equal("unlocked", call.Status);
            Assert.Null(call.TargetProcessingStatus);
        }

        [Fact]
        public async Task CompleteOperatorVisaWorkAsync_RequiresApprovedSupplierPayment()
        {
            var (service, dbFactory, spClient) = CreateSut();
            spClient.RemoteVisa = MakeVisaDetail(42, countryId: 1, countryName: "BAHRAIN", processingStatus: "under review");

            using (var db = dbFactory.CreateDbContext())
            {
                db.SupplierPayments.Add(SupplierPayment.Create(
                    supplierId: 2,
                    amount: 5m,
                    paymentMethod: PaymentMethod.Wallet,
                    requestedByUserId: 8,
                    externalReference: "42",
                    serviceType: "Visa",
                    initialStatus: FinancialTransactionStatus.Pending));
                await db.SaveChangesAsync();
            }

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteOperatorVisaWorkAsync(42, currentUserId: 9, CancellationToken.None));

            Assert.Contains("first supplier payment", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(spClient.OperatorCompleteCalls);
        }

        [Fact]
        public async Task CompleteOperatorVisaWorkAsync_WithApprovedSupplierPayment_ForwardsToSalesPortal()
        {
            var (service, dbFactory, spClient) = CreateSut();
            spClient.RemoteVisa = MakeVisaDetail(42, countryId: 1, countryName: "BAHRAIN", processingStatus: "under review");

            using (var db = dbFactory.CreateDbContext())
            {
                db.SupplierPayments.Add(SupplierPayment.Create(
                    supplierId: 2,
                    amount: 5m,
                    paymentMethod: PaymentMethod.Wallet,
                    requestedByUserId: 8,
                    externalReference: "42",
                    serviceType: "Visa",
                    initialStatus: FinancialTransactionStatus.Approved));
                await db.SaveChangesAsync();
            }

            var res = await service.CompleteOperatorVisaWorkAsync(42, currentUserId: 9, CancellationToken.None);

            Assert.True(res.Success);
            Assert.Equal("Operator Work Complete", res.ProcessingStatus);
            var forwarded = Assert.Single(spClient.OperatorCompleteCalls);
            Assert.Equal((42L, 9L), forwarded);
        }

        [Fact]
        public async Task GetVisaApplicationsAsync_EnrichesHasOperationsAlert_ForApprovedPaymentsAndRejectPending()
        {
            var (service, dbFactory, spClient) = CreateSut();
            spClient.RemoteVisaList = new List<VisaApplicationSummaryResponse>
            {
                new(101, "Head A", "Visit", "customer", "Wallet", "under review", "success", 50m, 0m, 1, DateTime.UtcNow, "TXSVISA101"),
                new(102, "Head B", "Visit", "customer", "Wallet", "processing", "success", 50m, 0m, 1, DateTime.UtcNow, "TXSVISA102"),
                new(103, "Head C", "Visit", "customer", "Wallet", "under review", "success", 50m, 0m, 1, DateTime.UtcNow, "TXSVISA103", OperationClosed: true),
                new(104, "Head D", "Visit", "customer", "Wallet", "Operator Work Complete", "success", 50m, 0m, 1, DateTime.UtcNow, "TXSVISA104"),
                new(105, "Head E", "Visit", "customer", "Wallet", "reject_pending", "success", 50m, 0m, 1, DateTime.UtcNow, "TXSVISA105")
            };

            using (var db = dbFactory.CreateDbContext())
            {
                db.SupplierPayments.AddRange(
                    // 101 has Approved payment -> should alert
                    SupplierPayment.Create(2, 5m, PaymentMethod.Wallet, 8, externalReference: "101", serviceType: "Visa", initialStatus: FinancialTransactionStatus.Approved),
                    // 102 only has Pending payment -> should NOT alert
                    SupplierPayment.Create(2, 5m, PaymentMethod.Wallet, 8, externalReference: "102", serviceType: "Visa", initialStatus: FinancialTransactionStatus.Pending),
                    // 103 has Approved payment but OperationClosed = true -> should NOT alert
                    SupplierPayment.Create(2, 5m, PaymentMethod.Wallet, 8, externalReference: "103", serviceType: "Visa", initialStatus: FinancialTransactionStatus.Approved),
                    // 104 has Approved payment but already Operator Work Complete -> should NOT alert
                    SupplierPayment.Create(2, 5m, PaymentMethod.Wallet, 8, externalReference: "104", serviceType: "Visa", initialStatus: FinancialTransactionStatus.Approved)
                );
                await db.SaveChangesAsync();
            }

            var page = await service.GetVisaApplicationsAsync(1, 10, null, null, null, null, CancellationToken.None);

            var r101 = Assert.Single(page.Items, x => x.Id == 101);
            var r102 = Assert.Single(page.Items, x => x.Id == 102);
            var r103 = Assert.Single(page.Items, x => x.Id == 103);
            var r104 = Assert.Single(page.Items, x => x.Id == 104);
            var r105 = Assert.Single(page.Items, x => x.Id == 105);

            Assert.True(r101.HasApprovedSupplierPayment);
            Assert.True(r101.HasOperationsAlert);

            Assert.False(r102.HasApprovedSupplierPayment);
            Assert.False(r102.HasOperationsAlert);

            Assert.False(r103.HasOperationsAlert);
            Assert.False(r104.HasOperationsAlert);

            Assert.True(r105.HasOperationsAlert);
        }
    }
}
