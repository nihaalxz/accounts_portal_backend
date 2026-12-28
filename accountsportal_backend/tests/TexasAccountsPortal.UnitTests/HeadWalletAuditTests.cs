using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Disputes;
using TexasAccountsPortal.Contracts.Reporting;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.BackgroundServices;
using TexasAccountsPortal.Infrastructure.Options;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class HeadWalletAuditTests
    {
        private sealed class InMemoryDbFactory : IDbContextFactory<AccountsDbContext>
        {
            private readonly DbContextOptions<AccountsDbContext> _options;

            public InMemoryDbFactory(DbContextOptions<AccountsDbContext> options)
            {
                _options = options;
            }

            public AccountsDbContext CreateDbContext() => new AccountsDbContext(_options);
        }

        private sealed class FakeAuditSalesPortalClient : ISalesPortalClient
        {
            private readonly List<HeadSummaryResponse> _heads;
            private readonly Dictionary<long, HeadDetailResponse> _details;
            private readonly Dictionary<long, List<HeadLedgerEntryResponse>> _ledgers;

            public FakeAuditSalesPortalClient(
                List<HeadSummaryResponse> heads,
                Dictionary<long, HeadDetailResponse> details,
                Dictionary<long, List<HeadLedgerEntryResponse>> ledgers)
            {
                _heads = heads;
                _details = details;
                _ledgers = ledgers;
            }

            public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type = null, CancellationToken ct = default)
                => GetHeadsAsync(page, pageSize, search, type, null, ct);

            public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, CancellationToken ct = default)
            {
                var paged = _heads.Skip((page - 1) * pageSize).Take(pageSize).ToList();
                return Task.FromResult(PagedResponse<HeadSummaryResponse>.Create(paged, _heads.Count, page, pageSize));
            }

            public Task<HeadDetailResponse?> GetHeadByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(_details.TryGetValue(id, out var d) ? d : null);

            public Task<PagedResponse<HeadLedgerEntryResponse>> GetHeadLedgerAsync(long headId, string? type, int page, int pageSize, CancellationToken ct)
            {
                var items = _ledgers.TryGetValue(headId, out var list) ? list : new List<HeadLedgerEntryResponse>();
                var paged = items.Skip((page - 1) * pageSize).Take(pageSize).ToList();
                return Task.FromResult(PagedResponse<HeadLedgerEntryResponse>.Create(paged, items.Count, page, pageSize));
            }

            public Task SyncSupplierCostAsync(string referenceType, string referenceId, decimal netCost, decimal salesReturns, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task SyncGovtFeeUpdateAsync(string serviceType, string externalReference, long paymentId, decimal amount, long? supplierId, string? supplierName, string? referenceNumber, string? description, string? status = "verified", string? salesFeeRowKey = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Func<long, decimal, string, CancellationToken, Task>? OnCreditHeadWallet { get; set; }
            public Func<long, decimal, string, CancellationToken, Task>? OnDebitHeadWallet { get; set; }

            public Task CreditHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken)
                => OnCreditHeadWallet != null ? OnCreditHeadWallet(headId, amount, reason, cancellationToken) : Task.CompletedTask;

            public Task DebitHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken)
                => OnDebitHeadWallet != null ? OnDebitHeadWallet(headId, amount, reason, cancellationToken) : Task.CompletedTask;
            public Task<decimal> GetServiceSaleAmountAsync(string serviceType, string serviceId, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<DashboardSummaryResponse> GetDashboardSummaryAsync(CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<FlightBookingSummaryResponse>> GetFlightBookingsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<FlightBookingDetailResponse?> GetFlightBookingByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<HotelBookingSummaryResponse>> GetHotelBookingsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<HotelBookingDetailResponse?> GetHotelBookingByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<VisaApplicationDetailResponse?> GetVisaApplicationByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<VfsAppointmentSummaryResponse>> GetVfsAppointmentsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<VfsAppointmentDetailResponse?> GetVfsAppointmentByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<HolidayPackageSummaryResponse>> GetHolidayPackagesAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<HolidayPackageDetailResponse?> GetHolidayPackageByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<TransportationSummaryResponse>> GetTransportationsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<TransportationDetailResponse?> GetTransportationByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<OtherServiceSummaryResponse>> GetOtherServicesAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<OtherServiceDetailResponse?> GetOtherServiceByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<HeadDetailResponse?> UpdateHeadAsync(long id, UpdateHeadRequest request, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<HeadSummaryStatsResponse?> GetHeadsSummaryAsync(long? salesmanId = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<bool> DeleteHeadAsync(long id, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<PagedResponse<LeadSummaryResponse>> GetLeadsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
            public Task<LeadDetailResponse?> GetLeadByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<PagedResponse<ReceiptSummaryResponse>> GetReceiptsAsync(int page, int pageSize, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<ReceiptDetailResponse?> GetReceiptByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<ReceiptDetailResponse?> CreateReceiptAsync(CreateReceiptRequest request, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<ReceiptDetailResponse?> CreateReceiptAsync(CreateInternalReceiptRequest request, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<PagedResponse<HeadSummaryResponse>> GetSalesmanHeadsAsync(long salesmanId, string? search, int page, int pageSize, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<PagedResponse<OpenDealEntryResponse>> GetOpenDealsAsync(int page, int pageSize, string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<OpenDealsSummaryResponse> GetOpenDealsSummaryAsync(string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<OperationalBookingFinancialsSummaryResponse> GetBookingFinancialsSummaryAsync(DateTime? startDate = null, DateTime? endDate = null, string? dealStatus = null, long? salesmanId = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<IEnumerable<SalesmanResponse>> GetSalesmenAsync(CancellationToken ct) => throw new NotImplementedException();
            public Task<IEnumerable<SalesmanReportResponse>> GetSalesmenReportAsync(DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<IEnumerable<SalesmanServiceEntryResponse>> GetSalesmanServiceEntriesAsync(long salesmanId, string? salesmanName = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<IEnumerable<SalesmanProfitRecordResponse>> GetSalesmanProfitRecordsAsync(long salesmanId, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task UpdatePaymentStatusAsync(string serviceType, string id, string status, string? paymentReference = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task UpdateBookingProcessingStatusAsync(string serviceType, long id, string status, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task UpdateBookingOperationClosedAsync(string serviceType, long id, bool operationClosed, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task UpdateReceiptStatusDirectAsync(long receiptId, string status, string? paymentReference = null, string? bankName = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task SyncUserAsync(string name, string email, string? password, string userType, bool isActive, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<IEnumerable<SalesUserResponse>> GetSalesUsersAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task ToggleSalesUserStatusAsync(long id, bool isActive, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task ResetSalesUserPasswordAsync(long id, string newPassword, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task UpdateSalesUserEmailAsync(long id, string newEmail, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task<PagedResponse<DisputeResponse>> GetDisputesAsync(int page, int pageSize, string? status, string? search, string? sort, CancellationToken ct) => throw new NotImplementedException();
            public Task<DisputeResponse?> GetDisputeByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
            public Task<DisputesDashboardResponse> GetDisputesDashboardAsync(CancellationToken ct) => throw new NotImplementedException();
            public Task<DisputeResponse?> SubmitDisputeDecisionAsync(long id, DisputeDecisionRequest request, string resolvedBy, CancellationToken ct) => throw new NotImplementedException();
            public Task<Dictionary<string, string>> GetBatchDocumentNumbersAsync(List<(string ServiceType, string ExternalReference)> items, CancellationToken ct = default) => throw new NotImplementedException();
            public Task NotifySupplierPaymentApprovedAsync(string? serviceType, string? externalReference, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task UpdateSalesUserTargetsAsync(long userId, decimal monthlyTarget, decimal profitTarget, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task<PagedResponse<QuotationSummaryResponse>> GetQuotationsAsync(int page, int pageSize, string? search, string? clientType, long? salesmanId, DateTime? startDate, DateTime? endDate, string? status, CancellationToken ct) => throw new NotImplementedException();
            public Task<QuotationDetailResponse?> GetQuotationByIdAsync(string idOrDoc, CancellationToken ct) => throw new NotImplementedException();
            public Task<byte[]?> GetQuotationPdfAsync(string idOrDoc, CancellationToken ct) => throw new NotImplementedException();
            public Task<bool> UpdateQuotationStatusAsync(string idOrDoc, string status, string? note = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<bool> AddProfitAdjustmentAsync(SalesmanProfitAdjustmentRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task<IEnumerable<SalesmanProfitAdjustmentHistoryResponse>> GetProfitAdjustmentsAsync(long? salesmanId = null, string? bookingType = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        }

        [Fact]
        public async Task GetHeadWalletAuditAsync_DetectsLegacyAdjustmentAndFailedOutbox_WithoutMutatingState()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"HeadWalletAuditDb_{Guid.NewGuid()}")
                .Options;
            var factory = new InMemoryDbFactory(dbOptions);

            var t0 = new DateTime(2026, 11, 24, 10, 0, 0, DateTimeKind.Utc);

            using (var seedDb = factory.CreateDbContext())
            {
                // Head 528: Accounts-side withdrawal (-46.000) recorded in Transaction, failed DebitHeadWallet outbox
                seedDb.Transactions.Add(FinancialTransaction.Create(
                    transactionType: FinancialTransactionType.Outgoing,
                    amount: 46.000m,
                    paymentMethod: PaymentMethod.Cash,
                    createdBy: 1,
                    sourceAccountId: 1,
                    referenceType: TransactionReferenceType.Correction,
                    referenceId: "WDR-528-1",
                    description: "Withdrawal from Customer balance for EDWIN JOSE",
                    recipientType: RecipientType.Head,
                    recipientId: 528,
                    initialStatus: FinancialTransactionStatus.Approved
                ));

                seedDb.OutboxMessages.Add(new OutboxMessage
                {
                    MessageType = "DebitHeadWallet",
                    AggregateType = "Head",
                    AggregateId = "528",
                    Payload = "{\"HeadId\":528,\"Amount\":46.000,\"Reason\":\"Withdrawal from Customer balance\"}",
                    Status = "failed",
                    AttemptCount = 5,
                    LastError = "HTTP 500 Internal Server Error",
                    OccurredAt = t0.AddDays(4),
                    LastAttemptAt = t0.AddDays(4).AddMinutes(10)
                });

                // Local Agent 99: Wallet has 25.000m while real local ledger net is 0m -> mismatch
                var agent = new Agent { Id = 99, FirstName = "Alpha", LastName = "Agent", CreatedAt = t0 };
                agent.CreditWallet(25.000m);
                seedDb.Agents.Add(agent);

                await seedDb.SaveChangesAsync();
            }

            var heads = new List<HeadSummaryResponse>
            {
                new(528, "EDWIN", "JOSE", "edwin@gmail.com", "97333475172", "Indian", "customer", "active", 46.000m, t0),
                new(100, "BALANCED", "CUSTOMER", "bal@example.com", "97330000000", "Bahraini", "customer", "active", 10.000m, t0)
            };

            var details = new Dictionary<long, HeadDetailResponse>
            {
                [528] = new(528, "EDWIN", "JOSE", "edwin@gmail.com", "97333475172", "Indian", "customer", "active", 46.000m, null, t0),
                [100] = new(100, "BALANCED", "CUSTOMER", "bal@example.com", "97330000000", "Bahraini", "customer", "active", 10.000m, null, t0)
            };

            var ledgers = new Dictionary<long, List<HeadLedgerEntryResponse>>
            {
                [528] = new()
                {
                    new(1, "visa", "Visa #1265", 23.000m, 0m, 0m, t0, "Credit"),
                    new(2, "visa", "Visa #1266", 23.000m, 0m, 0m, t0.AddMinutes(1), "Credit"),
                    new(3, "deposit", "Deposit #1", 0m, 46.000m, 0m, t0.AddMinutes(2), "Online"),
                    new(4, "visa_application_rejection", "Refund #1", 0m, 23.000m, 0m, t0.AddDays(1), null),
                    new(5, "visa_application_rejection", "Refund #2", 0m, 23.000m, 0m, t0.AddDays(1).AddMinutes(1), null)
                },
                [100] = new()
                {
                    new(10, "deposit", "Cash deposit", 0m, 10.000m, 10.000m, t0, "Cash")
                }
            };

            var service = new SalesEntriesService(
                factory,
                new FakeAuditSalesPortalClient(heads, details, ledgers),
                null!,
                null!,
                null!);

            var report = await service.GetHeadWalletAuditAsync();

            Assert.Equal(3, report.TotalHeadsChecked);
            Assert.Equal(2, report.CustomerHeadsChecked);
            Assert.Equal(1, report.AgentsChecked);
            Assert.Equal(1, report.BalancedHeadsCount);
            Assert.Equal(2, report.MismatchedHeadsCount);
            Assert.Equal(71.000m, report.TotalAbsoluteDiscrepancy);
            Assert.Equal(1, report.UnprocessedOutboxCount);
            Assert.Equal(1, report.FailedOutboxCount);

            var edwin = Assert.Single(report.Mismatches, m => m.HeadId == 528);
            Assert.Equal("customer", edwin.HeadType);
            Assert.Equal(46.000m, edwin.LiveWallet);
            Assert.Equal(0.000m, edwin.RealLedgerNet);
            Assert.Equal(46.000m, edwin.AdjustmentDiff);
            Assert.Equal(92.000m, edwin.RealCredits);
            Assert.Equal(92.000m, edwin.RealDebits);
            Assert.Equal(1, edwin.UnprocessedOutboxCount);
            Assert.Equal(1, edwin.FailedOutboxCount);
            Assert.Equal("failed", edwin.LatestOutboxStatus);
            Assert.Contains("Unprocessed outbox sync", edwin.SuspectedCause);
            Assert.Contains("-46.000", edwin.SuspectedCause);

            var agentMismatch = Assert.Single(report.Mismatches, m => m.HeadId == 99);
            Assert.Equal("agent", agentMismatch.HeadType);
            Assert.Equal(25.000m, agentMismatch.AdjustmentDiff);

            // Confirm database remained untouched (strictly read-only)
            using var verifyDb = factory.CreateDbContext();
            var storedOutbox = await verifyDb.OutboxMessages.SingleAsync();
            Assert.Equal("failed", storedOutbox.Status);
            var storedAgent = await verifyDb.Agents.SingleAsync(a => a.Id == 99);
            Assert.Equal(25.000m, storedAgent.Wallet);

            // Confirm CSV builder formats headers and mismatched rows accurately
            var csvText = SalesEntriesService.BuildHeadWalletAuditCsv(report);
            Assert.Contains("HeadId,Name,HeadType,LiveWallet,RealLedgerNet,AdjustmentDiff", csvText);
            Assert.Contains("528,EDWIN JOSE,customer,46.000,0.000,46.000", csvText);
        }

        [Fact]
        public async Task RetryHeadWalletOutboxAsync_ProcessesFailedRowsAndPreservesFailures()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"RetryOutboxDb_{Guid.NewGuid()}")
                .Options;
            var factory = new InMemoryDbFactory(dbOptions);

            var id528 = Guid.NewGuid();
            var id520 = Guid.NewGuid();
            var idProcessed = Guid.NewGuid();

            using (var seedDb = factory.CreateDbContext())
            {
                seedDb.OutboxMessages.AddRange(
                    new OutboxMessage
                    {
                        Id = id528,
                        MessageType = "DebitHeadWallet",
                        AggregateType = "Head",
                        AggregateId = "528",
                        Payload = "{\"HeadId\":528,\"Amount\":46.000,\"Reason\":\"Withdrawal from Customer balance for EDWIN JOSE\"}",
                        Status = "failed",
                        AttemptCount = 5,
                        LastError = "405"
                    },
                    new OutboxMessage
                    {
                        Id = id520,
                        MessageType = "DebitHeadWallet",
                        AggregateType = "Head",
                        AggregateId = "520",
                        Payload = "{\"HeadId\":520,\"Amount\":126.000,\"Reason\":\"Withdrawal from Customer balance for JITHINRAJ\"}",
                        Status = "failed",
                        AttemptCount = 5,
                        LastError = "405"
                    },
                    new OutboxMessage
                    {
                        Id = idProcessed,
                        MessageType = "DebitHeadWallet",
                        AggregateType = "Head",
                        AggregateId = "100",
                        Payload = "{\"HeadId\":100,\"Amount\":10.000,\"Reason\":\"Already done\"}",
                        Status = "processed",
                        AttemptCount = 1,
                        ProcessedAt = DateTime.UtcNow.AddDays(-1)
                    });
                await seedDb.SaveChangesAsync();
            }

            var calls = new List<(long HeadId, decimal Amount)>();
            var fakeClient = new FakeAuditSalesPortalClient(
                new List<HeadSummaryResponse>(),
                new Dictionary<long, HeadDetailResponse>(),
                new Dictionary<long, List<HeadLedgerEntryResponse>>())
            {
                OnDebitHeadWallet = (headId, amount, _, _) =>
                {
                    if (headId == 520)
                    {
                        throw new HttpRequestException("HTTP 405 (MethodNotAllowed) on POST https://api-sales.texastravels.cloud/api/internal/wallet/heads/520/debit");
                    }
                    calls.Add((headId, amount));
                    return Task.CompletedTask;
                }
            };

            var service = new SalesEntriesService(factory, fakeClient, null!, null!, null!);

            var response = await service.RetryHeadWalletOutboxAsync(
                new RetryHeadWalletOutboxRequest(new List<Guid> { id528, id520, idProcessed }));

            Assert.Equal(2, response.AttemptedCount);
            Assert.Equal(1, response.SucceededCount);
            Assert.Equal(1, response.FailedCount);
            Assert.Single(calls);
            Assert.Equal((528L, 46.000m), calls[0]);

            using var verifyDb = factory.CreateDbContext();
            var row528 = await verifyDb.OutboxMessages.SingleAsync(m => m.Id == id528);
            Assert.Equal("processed", row528.Status);
            Assert.Null(row528.LastError);
            Assert.NotNull(row528.ProcessedAt);
            Assert.Equal(6, row528.AttemptCount);

            var row520 = await verifyDb.OutboxMessages.SingleAsync(m => m.Id == id520);
            Assert.Equal("failed", row520.Status);
            Assert.Contains("405", row520.LastError);
            Assert.Equal(6, row520.AttemptCount);
        }

        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

            public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(_responder(request));
        }

        [Fact]
        public async Task SalesPortalClient_DebitHeadWalletAsync_IncludesHttpMethodUriAndBodyOnError()
        {
            var handler = new StubHttpMessageHandler(req => new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
            {
                RequestMessage = req,
                Content = new StringContent("Method POST not allowed on proxy")
            });

            using var httpClient = new HttpClient(handler);
            var client = new SalesPortalClient(
                httpClient,
                Options.Create(new SalesPortalOptions { BaseUrl = "https://api-sales.texastravels.cloud", ApiKey = "test" }),
                NullLogger<SalesPortalClient>.Instance);

            var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
                client.DebitHeadWalletAsync(528, 46.000m, "Repair test", CancellationToken.None));

            Assert.Contains("HTTP 405", ex.Message);
            Assert.Contains("POST https://api-sales.texastravels.cloud/api/internal/wallet/heads/528/debit", ex.Message);
            Assert.Contains("Method POST not allowed on proxy", ex.Message);
        }

        [Fact]
        public async Task GetHeadLedgerAndAudit_ExcludesFailedAccountsReceipts_ForHead8Scenario()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"Head8FailedReceiptDb_{Guid.NewGuid()}")
                .Options;
            var factory = new InMemoryDbFactory(dbOptions);
            var t0 = new DateTime(2026, 11, 7, 13, 0, 0, DateTimeKind.Utc);

            using (var seedDb = factory.CreateDbContext())
            {
                seedDb.AccountsReceipts.AddRange(
                    new AccountsReceipt
                    {
                        Id = 1,
                        ReceiptNumber = "TXS-ARCPT-20261107153442-559",
                        DestinationType = "bank",
                        Amount = 90.000m,
                        ClientType = "customer",
                        HeadId = 8,
                        Status = "failed",
                        SyncStatus = "Failed",
                        ReceiptDate = t0.AddDays(-6)
                    },
                    new AccountsReceipt
                    {
                        Id = 2,
                        ReceiptNumber = "TXS-ARCPT-20261107160312-785",
                        DestinationType = "bank",
                        Amount = 90.000m,
                        ClientType = "customer",
                        HeadId = 8,
                        Status = "failed",
                        SyncStatus = "Failed",
                        ReceiptDate = t0
                    });
                await seedDb.SaveChangesAsync();
            }

            var heads = new List<HeadSummaryResponse>
            {
                new(8, "RAMJAN", "BAH", "ramjan@example.com", "97330000008", "Bangladeshi", "customer", "active", -10.000m, t0)
            };
            var details = new Dictionary<long, HeadDetailResponse>
            {
                [8] = new(8, "RAMJAN", "BAH", "ramjan@example.com", "97330000008", "Bangladeshi", "customer", "active", -10.000m, null, t0)
            };
            var ledgers = new Dictionary<long, List<HeadLedgerEntryResponse>>
            {
                [8] = new()
                {
                    new(11, "Visa", "Visa Application #7", 50.000m, 0m, 0m, t0.AddMinutes(14), "credit"),
                    new(12, "Visa", "Visa Application #8", 50.000m, 0m, 0m, t0.AddMinutes(15), "credit"),
                    new(58, "deposit", "Deposit #TXSRCPT000072", 0m, 90.000m, 0m, t0.AddHours(3), "online")
                }
            };

            var service = new SalesEntriesService(
                factory,
                new FakeAuditSalesPortalClient(heads, details, ledgers),
                null!,
                null!,
                null!);

            var ledger = await service.GetHeadLedgerAsync(8, null, 1, 50);
            Assert.Equal(3, ledger.TotalCount);
            Assert.DoesNotContain(ledger.Items, e => e.Type == "adjustment");
            Assert.DoesNotContain(ledger.Items, e => e.Description.Contains("TXS-ARCPT-20261107"));

            var audit = await service.GetHeadWalletAuditAsync();
            Assert.Equal(1, audit.BalancedHeadsCount);
            Assert.Equal(0, audit.MismatchedHeadsCount);
            Assert.Empty(audit.Mismatches);
        }

        [Fact]
        public async Task ReconcileHeadWalletAsync_DebitsHead28_AndEnforcesGuardrails()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"ReconcileHead28Db_{Guid.NewGuid()}")
                .Options;
            var factory = new InMemoryDbFactory(dbOptions);
            var t0 = new DateTime(2026, 11, 7, 15, 0, 0, DateTimeKind.Utc);

            var liveWallet = 20.000m;
            var details = new Dictionary<long, HeadDetailResponse>
            {
                [28] = new(28, "SHAKILA", "SUPER MARKET", "shakila@example.com", "97330000028", "Bahraini", "customer", "active", liveWallet, null, t0)
            };
            var ledgers = new Dictionary<long, List<HeadLedgerEntryResponse>>
            {
                [28] = new()
                {
                    new(37, "Visa", "Visa #30", 50.000m, 0m, 0m, t0, "credit"),
                    new(64, "Visa", "Visa #43", 15.000m, 0m, 0m, t0.AddMinutes(1), "credit"),
                    new(112, "deposit", "Deposit #101", 0m, 50.000m, 0m, t0.AddMinutes(2), "online"),
                    new(114, "deposit", "Deposit #103", 0m, 5.000m, 0m, t0.AddMinutes(3), "online"),
                    new(252, "visa_application_rejection", "Refund #43", 0m, 15.000m, 0m, t0.AddHours(1), null),
                    new(256, "visa_application_payable_adjustment", "Payable adj #43", 0m, 10.000m, 0m, t0.AddHours(2), null)
                }
            };

            var debits = new List<(long HeadId, decimal Amount)>();
            var fakeClient = new FakeAuditSalesPortalClient(new List<HeadSummaryResponse>(), details, ledgers)
            {
                OnDebitHeadWallet = (headId, amount, _, _) =>
                {
                    debits.Add((headId, amount));
                    details[headId] = details[headId] with { Wallet = details[headId].Wallet - amount };
                    return Task.CompletedTask;
                }
            };

            var service = new SalesEntriesService(factory, fakeClient, null!, null!, null!);

            // Guardrail: mismatch on ExpectedAdjustmentDiff rejects without calling Sales Portal
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReconcileHeadWalletAsync(new ReconcileHeadWalletRequest(28, 99.000m)));
            Assert.Empty(debits);

            // Exact reconcile: debits 5.000m to bring 20.000 -> 15.000
            var result = await service.ReconcileHeadWalletAsync(new ReconcileHeadWalletRequest(28, 5.000m, "Align Head #28"));
            Assert.False(result.AlreadyBalanced);
            Assert.Equal("DebitHeadWallet", result.Action);
            Assert.Equal(20.000m, result.PreviousLiveWallet);
            Assert.Equal(15.000m, result.RealLedgerNet);
            Assert.Equal(5.000m, result.PreviousAdjustmentDiff);
            Assert.Equal(-5.000m, result.AppliedAdjustment);
            Assert.Equal(15.000m, result.NewLiveWallet);
            Assert.Equal(0m, result.NewAdjustmentDiff);
            Assert.Single(debits);
            Assert.Equal((28L, 5.000m), debits[0]);

            // Idempotency: second call is a no-op
            var second = await service.ReconcileHeadWalletAsync(new ReconcileHeadWalletRequest(28));
            Assert.True(second.AlreadyBalanced);
            Assert.Equal("None", second.Action);
            Assert.Single(debits);
        }

        [Fact]
        public void OutboxProcessor_ComputeRetryDelay_FollowsStagedScheduleAndDefaults15Retries()
        {
            var opts = new OutboxOptions();
            Assert.Equal(15, opts.MaxRetryCount);

            Assert.Equal(TimeSpan.FromSeconds(20), OutboxProcessor.ComputeRetryDelay(1));
            Assert.Equal(TimeSpan.FromSeconds(40), OutboxProcessor.ComputeRetryDelay(2));
            Assert.Equal(TimeSpan.FromSeconds(80), OutboxProcessor.ComputeRetryDelay(3));
            Assert.Equal(TimeSpan.FromMinutes(5), OutboxProcessor.ComputeRetryDelay(4));
            Assert.Equal(TimeSpan.FromMinutes(15), OutboxProcessor.ComputeRetryDelay(5));
            Assert.Equal(TimeSpan.FromMinutes(30), OutboxProcessor.ComputeRetryDelay(6));
            Assert.Equal(TimeSpan.FromMinutes(30), OutboxProcessor.ComputeRetryDelay(14));
        }

        [Fact]
        public async Task SalesPortalClient_CreditAndDebit_SendXIdempotencyKeyHeaderWhenProvided()
        {
            var captured = new List<(string Path, string? IdempotencyKey)>();
            var handler = new StubHttpMessageHandler(req =>
            {
                string? key = req.Headers.TryGetValues("X-Idempotency-Key", out var vals)
                    ? vals.FirstOrDefault()
                    : null;
                captured.Add((req.RequestUri?.AbsolutePath ?? "", key));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = req,
                    Content = new StringContent("{\"success\":true,\"walletBalance\":0}")
                };
            });

            using var httpClient = new HttpClient(handler);
            var client = new SalesPortalClient(
                httpClient,
                Options.Create(new SalesPortalOptions { BaseUrl = "https://api-sales.texastravels.cloud", ApiKey = "test" }),
                NullLogger<SalesPortalClient>.Instance);

            var outboxId = Guid.NewGuid().ToString();
            await client.DebitHeadWalletAsync(528, 46.000m, "Debit test", outboxId, CancellationToken.None);
            await client.CreditHeadWalletAsync(528, 10.000m, "Credit test", outboxId, CancellationToken.None);
            await client.DebitHeadWalletAsync(528, 5.000m, "No-key debit", CancellationToken.None);

            Assert.Equal(3, captured.Count);
            Assert.Equal(("/api/internal/wallet/heads/528/debit", outboxId), captured[0]);
            Assert.Equal(("/api/internal/wallet/heads/528/credit", outboxId), captured[1]);
            Assert.Equal(("/api/internal/wallet/heads/528/debit", (string?)null), captured[2]);
        }

        [Fact]
        public async Task SalesPortalClient_UpdateHeadAsync_Handles200And404And400()
        {
            var req = new UpdateHeadRequest("jorgein", null, "customer", "+973742", "nihf@gmail.com", "Bahraini", "h");

            // 1. 404 NotFound -> null
            using (var http404 = new HttpClient(new StubHttpMessageHandler(r => new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = r })))
            {
                var client = new SalesPortalClient(http404, Options.Create(new SalesPortalOptions { BaseUrl = "https://api-sales.texastravels.cloud", ApiKey = "test" }), NullLogger<SalesPortalClient>.Instance);
                var result = await client.UpdateHeadAsync(4, req);
                Assert.Null(result);
            }

            // 2. 400 BadRequest -> throws InvalidOperationException with parsed message
            using (var http400 = new HttpClient(new StubHttpMessageHandler(r => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                RequestMessage = r,
                Content = new StringContent("{\"message\":\"Email address is already in use by another customer head.\"}")
            })))
            {
                var client = new SalesPortalClient(http400, Options.Create(new SalesPortalOptions { BaseUrl = "https://api-sales.texastravels.cloud", ApiKey = "test" }), NullLogger<SalesPortalClient>.Instance);
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.UpdateHeadAsync(4, req));
                Assert.Contains("Email address is already in use", ex.Message);
            }
        }

        [Fact]
        public async Task GetHeadLedgerAsync_MirroredSalesReturn_DeduplicatesAndMatchesWallet()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"Head400SalesReturnDb_{Guid.NewGuid()}")
                .Options;
            var factory = new InMemoryDbFactory(dbOptions);
            var t0 = new DateTime(2026, 12, 9, 17, 53, 21, DateTimeKind.Utc);

            using (var db = factory.CreateDbContext())
            {
                var sr = SalesReturn.Create(
                    RecipientType.Head,
                    400,
                    "TXSFLT787887",
                    170.000m,
                    "Customer refund for Flights TXSFLT787887",
                    requestedByUserId: 1,
                    serviceType: "Flight",
                    externalReference: "TXSFLT787887");
                sr.DocumentNumber = "TXSSR202612090659302512";
                sr.Approve(1);
                db.SalesReturns.Add(sr);
                await db.SaveChangesAsync();
            }

            var details = new Dictionary<long, HeadDetailResponse>
            {
                [400] = new(400, "ABINAYA", "AYYANAR", "abinaya@texas.com", "+918098315508", "Indian", "customer", "active", 18.000m, null, t0.AddDays(-24))
            };
            var ledgers = new Dictionary<long, List<HeadLedgerEntryResponse>>
            {
                [400] = new()
                {
                    new(1705, "flight_booking", "Flight Booking #109", 170.000m, 0m, 0m, t0.AddDays(-24), "credit"),
                    new(2407, "receipt", "Deposit #TXSRCPT000873", 0m, 170.000m, 0m, t0.AddDays(-16), "online"),
                    new(2424, "visa_application", "Visa Application #1243", 15.000m, 0m, 0m, t0.AddDays(-16).AddMinutes(1), "credit"),
                    new(2430, "receipt", "Deposit #TXSRCPT000889", 0m, 5.000m, 0m, t0.AddDays(-16).AddMinutes(2), "online"),
                    new(2955, "flight_booking", "Flight Booking #210", 92.000m, 0m, 0m, t0.AddDays(-9), "credit"),
                    new(13702, "visa_application", "Visa Application #11777", 50.000m, 0m, 0m, t0.AddDays(-1), "credit"),
                    // Mirrored HeadLedgers entry from CreditHeadWallet outbox handler (different ID 13851 != SalesReturn.Id)
                    new(13851, "sales_return", "Sales Refund: Customer refund for Flights TXSFLT787887", 0m, 170.000m, 0m, t0.AddSeconds(3), null, 639324356041423525L)
                }
            };

            var service = new SalesEntriesService(
                factory,
                new FakeAuditSalesPortalClient(new List<HeadSummaryResponse>(), details, ledgers),
                null!,
                null!,
                null!);

            var ledger = await service.GetHeadLedgerAsync(400, null, 1, 50);

            var salesReturnEntries = ledger.Items.Where(e => string.Equals(e.Type, "sales_return", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Single(salesReturnEntries);
            Assert.Equal(170.000m, salesReturnEntries[0].Credit);
            Assert.Contains("TXSSR202612090659302512", salesReturnEntries[0].Description);
            Assert.DoesNotContain(ledger.Items, e => e.Type == "adjustment");
            Assert.Equal(18.000m, ledger.Items.Sum(e => e.Credit - e.Debit));
        }

        [Fact]
        public async Task GetHeadLedgerAsync_StandaloneSalesPortalSalesReturn_IsPreserved()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"StandaloneSalesReturnDb_{Guid.NewGuid()}")
                .Options;
            var factory = new InMemoryDbFactory(dbOptions);
            var t0 = new DateTime(2026, 12, 6, 20, 17, 49, DateTimeKind.Utc);

            var details = new Dictionary<long, HeadDetailResponse>
            {
                [679] = new(679, "AKBAR", "HEAD", "akbar@texas.com", "97300000679", "Bahraini", "customer", "active", 98.410m, null, t0.AddDays(-5))
            };
            var ledgers = new Dictionary<long, List<HeadLedgerEntryResponse>>
            {
                [679] = new()
                {
                    new(13470, "sales_return", "refund from akbar travels bahrain", 0m, 98.410m, 0m, t0, null)
                }
            };

            var service = new SalesEntriesService(
                factory,
                new FakeAuditSalesPortalClient(new List<HeadSummaryResponse>(), details, ledgers),
                null!,
                null!,
                null!);

            var ledger = await service.GetHeadLedgerAsync(679, null, 1, 50);

            Assert.Single(ledger.Items);
            Assert.Equal("sales_return", ledger.Items[0].Type);
            Assert.Equal(98.410m, ledger.Items[0].Credit);
            Assert.DoesNotContain(ledger.Items, e => e.Type == "adjustment");
        }

        [Fact]
        public async Task GetHeadLedgerAsync_ExcludesPendingAndRejectedWithdrawals_AndAvoidsJournalIdCollision()
        {
            var dbOptions = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"HeadWithdrawalLedgerDb_{Guid.NewGuid()}")
                .Options;
            var factory = new InMemoryDbFactory(dbOptions);
            var t0 = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

            await using (var db = new AccountsDbContext(dbOptions))
            {
                // Journal #1: direct credit 100 BHD to customer head #501
                var journal = new Journal
                {
                    Id = 1L,
                    JournalNumber = "JRN-COLLIDE-1",
                    TransferReference = Journal.BuildTransferReference("JRN-COLLIDE-1", Journal.EntryModeTransfer),
                    DebitPartyType = "bank",
                    DebitPartyId = 1,
                    CreditPartyType = "head",
                    CreditPartyId = 501,
                    Amount = 100.000m,
                    Status = FinancialTransactionStatus.Approved,
                    Note = "Credit top-up",
                    CreatedBy = 1,
                    ApprovedBy = 1,
                    ApprovedAt = t0.AddMinutes(-10),
                    CreatedAt = t0.AddMinutes(-10)
                };
                db.Journals.Add(journal);

                // Approved Head Withdrawal #1 (same numeric Id=1 as Journal #1) for 40 BHD
                var approvedWd = FinancialTransaction.Create(
                    FinancialTransactionType.Outgoing, 40.000m, PaymentMethod.Bank, 1,
                    sourceBankId: 1,
                    referenceType: null,
                    description: "Withdrawal from Customer balance for HEAD 501",
                    recipientType: RecipientType.Head,
                    recipientId: 501,
                    initialStatus: FinancialTransactionStatus.Pending);
                typeof(FinancialTransaction).GetProperty(nameof(FinancialTransaction.Id))!.SetValue(approvedWd, 1L);
                approvedWd.Approve(1);

                // Pending Head Withdrawal #2 for 25 BHD (must NOT appear in ledger)
                var pendingWd = FinancialTransaction.Create(
                    FinancialTransactionType.Outgoing, 25.000m, PaymentMethod.Cash, 2,
                    sourceAccountId: 1,
                    referenceType: null,
                    description: "Pending Withdrawal from Customer balance for HEAD 501",
                    recipientType: RecipientType.Head,
                    recipientId: 501,
                    initialStatus: FinancialTransactionStatus.Pending);
                typeof(FinancialTransaction).GetProperty(nameof(FinancialTransaction.Id))!.SetValue(pendingWd, 2L);

                // Rejected Head Withdrawal #3 for 15 BHD (must NOT appear in ledger)
                var rejectedWd = FinancialTransaction.Create(
                    FinancialTransactionType.Outgoing, 15.000m, PaymentMethod.Cash, 2,
                    sourceAccountId: 1,
                    referenceType: null,
                    description: "Rejected Withdrawal from Customer balance for HEAD 501",
                    recipientType: RecipientType.Head,
                    recipientId: 501,
                    initialStatus: FinancialTransactionStatus.Pending);
                typeof(FinancialTransaction).GetProperty(nameof(FinancialTransaction.Id))!.SetValue(rejectedWd, 3L);
                rejectedWd.Reject(1, "Insufficient drawer");

                db.Transactions.AddRange(approvedWd, pendingWd, rejectedWd);
                await db.SaveChangesAsync();
            }

            var details = new Dictionary<long, HeadDetailResponse>
            {
                [501] = new(501, "HEAD", "501", "h501@texas.com", "33000501", "Bahraini", "customer", "active", 60.000m, null, t0.AddDays(-1))
            };
            var ledgers = new Dictionary<long, List<HeadLedgerEntryResponse>>
            {
                [501] = new()
            };

            var service = new SalesEntriesService(
                factory,
                new FakeAuditSalesPortalClient(new List<HeadSummaryResponse>(), details, ledgers),
                null!,
                null!,
                null!);

            var ledger = await service.GetHeadLedgerAsync(501, null, 1, 50);

            Assert.Contains(ledger.Items, e => e.Type == "journal_transfer" && e.Credit == 100.000m);
            Assert.Contains(ledger.Items, e => e.Type == "outgoing" && e.Debit == 40.000m);
            Assert.DoesNotContain(ledger.Items, e => e.Debit == 25.000m || e.Debit == 15.000m);
            Assert.DoesNotContain(ledger.Items, e => e.Type == "adjustment");
            Assert.Equal(60.000m, ledger.Items.Sum(e => e.Credit - e.Debit));
        }
    }
}
