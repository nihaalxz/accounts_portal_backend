using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.DealCancellations;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class DealCancellationServiceTests
    {
        private sealed class RecordingDealCancelSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
        {
            public FlightBookingDetailResponse? Flight { get; set; }
            public HotelBookingDetailResponse? Hotel { get; set; }
            public VfsAppointmentDetailResponse? Vfs { get; set; }
            public HolidayPackageDetailResponse? Holiday { get; set; }
            public TransportationDetailResponse? Transport { get; set; }
            public OtherServiceDetailResponse? Other { get; set; }

            public List<(string ServiceType, long Id, long ProcessedBy, string? Reason, decimal AdditionalDeduction)> ExecuteCalls { get; } = new();
            public bool ForceExecutionFailure { get; set; }
            public string? ExecutionFailureMessage { get; set; }

            Task<FlightBookingDetailResponse?> ISalesPortalClient.GetFlightBookingByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Flight != null && Flight.Id == id ? Flight : null);

            Task<HotelBookingDetailResponse?> ISalesPortalClient.GetHotelBookingByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Hotel != null && Hotel.Id == id ? Hotel : null);

            Task<VfsAppointmentDetailResponse?> ISalesPortalClient.GetVfsAppointmentByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Vfs != null && Vfs.Id == id ? Vfs : null);

            Task<HolidayPackageDetailResponse?> ISalesPortalClient.GetHolidayPackageByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Holiday != null && Holiday.Id == id ? Holiday : null);

            Task<TransportationDetailResponse?> ISalesPortalClient.GetTransportationByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Transport != null && Transport.Id == id ? Transport : null);

            Task<OtherServiceDetailResponse?> ISalesPortalClient.GetOtherServiceByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Other != null && Other.Id == id ? Other : null);

            Task<DealCancelExecutionResult> ISalesPortalClient.ExecuteDealCancelAsync(
                string serviceType,
                long id,
                long processedByUserId,
                string? reason,
                decimal additionalDeduction,
                CancellationToken cancellationToken)
            {
                ExecuteCalls.Add((serviceType, id, processedByUserId, reason, additionalDeduction));
                if (ForceExecutionFailure)
                {
                    return Task.FromResult(new DealCancelExecutionResult(
                        Success: false,
                        StatusCode: 400,
                        ServiceType: serviceType,
                        EntityId: id,
                        DocumentNumber: null,
                        ProcessingStatus: "processing",
                        OperationClosed: false,
                        RecreditedAmount: 0m,
                        RecipientType: null,
                        RecipientId: null,
                        ApprovedSupplierCost: 0m,
                        AdditionalDeduction: additionalDeduction,
                        Message: ExecutionFailureMessage ?? "Sales Portal failure"));
                }

                decimal payable = serviceType switch
                {
                    "Flight" => Flight?.PayableAmount ?? 0m,
                    "Hotel" => Hotel?.PayableAmount ?? 0m,
                    "VFS" => Vfs?.PayableAmount ?? 0m,
                    "Holiday" => Holiday?.PayableAmount ?? 0m,
                    "Transport" => Transport?.PayableAmount ?? 0m,
                    "Other" => Other?.PayableAmount ?? 0m,
                    _ => 0m
                };
                string? doc = serviceType switch
                {
                    "Flight" => Flight?.DocumentNumber,
                    "Hotel" => Hotel?.DocumentNumber,
                    "VFS" => Vfs?.DocumentNumber,
                    "Holiday" => Holiday?.DocumentNumber,
                    "Transport" => Transport?.DocumentNumber,
                    "Other" => Other?.DocumentNumber,
                    _ => null
                };
                long? recipientId = serviceType switch
                {
                    "Flight" => Flight?.HeadId ?? Flight?.AgentId,
                    "Hotel" => Hotel?.HeadId ?? Hotel?.AgentId,
                    "VFS" => Vfs?.HeadId ?? Vfs?.AgentId,
                    "Holiday" => Holiday?.HeadId ?? Holiday?.AgentId,
                    "Transport" => Transport?.HeadId ?? Transport?.AgentId,
                    "Other" => Other?.HeadId ?? Other?.AgentId,
                    _ => null
                };
                decimal approvedCost = 0m;
                decimal recredit = Math.Max(0m, payable - approvedCost - additionalDeduction);

                return Task.FromResult(new DealCancelExecutionResult(
                    Success: true,
                    StatusCode: 200,
                    ServiceType: serviceType,
                    EntityId: id,
                    DocumentNumber: doc,
                    ProcessingStatus: "Deal Cancelled",
                    OperationClosed: true,
                    RecreditedAmount: recredit,
                    RecipientType: "Head",
                    RecipientId: recipientId,
                    ApprovedSupplierCost: approvedCost,
                    AdditionalDeduction: additionalDeduction,
                    Message: "Cancelled"));
            }
        }

        private static (DealCancellationService Service, AccountsDbContext Db, RecordingDealCancelSalesPortalClient SalesClient) CreateSut()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"DealCancelServiceTests_{Guid.NewGuid()}")
                .Options;
            var db = new AccountsDbContext(options);
            var spClient = new RecordingDealCancelSalesPortalClient();
            var service = new DealCancellationService(db, spClient);
            return (service, db, spClient);
        }

        private static FlightBookingDetailResponse MakeFlight(
            long id = 10,
            decimal payable = 150m,
            string processingStatus = "processing",
            string paymentStatus = "success",
            bool isDealClosed = false,
            bool operationClosed = false,
            long? headId = 55,
            long? agentId = null,
            string clientType = "customer")
            => new(
                Id: id,
                UserId: 7,
                HeadId: headId,
                HeadName: headId.HasValue ? "Ali Head" : null,
                ClientType: clientType,
                Agent: agentId.HasValue ? "Agent Co" : null,
                AgentId: agentId,
                CareOf: null,
                Supplier: "Sup",
                FromLocation: "BAH",
                ToLocation: "DXB",
                PaymentMethod: "Wallet",
                BankId: null,
                BankName: null,
                PaymentStatus: paymentStatus,
                ProcessingStatus: processingStatus,
                PayableAmount: payable,
                PaymentProof: null,
                CreatedAt: DateTime.UtcNow,
                UpdatedAt: null,
                Passengers: new List<FlightPassengerResponse>(),
                DocumentNumber: $"TXSFLT{id:D6}",
                IsDealClosed: isDealClosed,
                OperationClosed: operationClosed);

        [Fact]
        public async Task CreateRequestAsync_NormalAccountant_CreatesPendingWithNetApprovedSupplierCost()
        {
            var (service, db, spClient) = CreateSut();
            spClient.Flight = MakeFlight(id: 101, payable: 200m);

            // Approved payment 80 + Pending payment 50 (ignored) - Approved purchase return 20 = 60 net approved cost
            db.SupplierPayments.AddRange(
                SupplierPayment.Create(1, 80m, PaymentMethod.Cash, 10, externalReference: "FLI-101", serviceType: "Flight", initialStatus: FinancialTransactionStatus.Approved),
                SupplierPayment.Create(1, 50m, PaymentMethod.Cash, 10, externalReference: "101", serviceType: "Flight", initialStatus: FinancialTransactionStatus.Pending));
            db.PurchaseReturns.Add(
                PurchaseReturn.Create(1, "TXSFLT000101", 20m, "Partial refund", 10, serviceType: "Flight", externalReference: "101", initialStatus: FinancialTransactionStatus.Approved));
            await db.SaveChangesAsync();

            var result = await service.CreateRequestAsync(
                new CreateDealCancellationRequest("flights", 101, "Customer changed plans", 0m, DirectApprove: false),
                actorUserId: 12,
                isMasterAccountant: false);

            Assert.Equal("Pending", result.Status);
            Assert.Equal("Flight", result.ServiceType);
            Assert.Equal(200m, result.PayableAmount);
            Assert.Equal(60m, result.ApprovedSupplierCost);
            Assert.Equal(0m, result.AdditionalDeduction);
            Assert.Equal(140m, result.RecreditAmount);
            Assert.Empty(spClient.ExecuteCalls);
        }

        [Fact]
        public async Task CreateRequestAsync_NormalAccountant_BlockedFromDirectApproveOrAdditionalDeduction()
        {
            var (service, _, spClient) = CreateSut();
            spClient.Flight = MakeFlight(id: 102, payable: 100m);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.CreateRequestAsync(
                    new CreateDealCancellationRequest("Flight", 102, "Bypass", 0m, DirectApprove: true),
                    actorUserId: 12,
                    isMasterAccountant: false));

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.CreateRequestAsync(
                    new CreateDealCancellationRequest("Flight", 102, "Bypass", 10m, DirectApprove: false),
                    actorUserId: 12,
                    isMasterAccountant: false));
        }

        [Fact]
        public async Task CreateRequestAsync_VisaService_IsRejected()
        {
            var (service, _, _) = CreateSut();

            var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                service.CreateRequestAsync(
                    new CreateDealCancellationRequest("visa", 10, "Nope"),
                    actorUserId: 1,
                    isMasterAccountant: true));

            Assert.Contains("Operations Portal", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task CreateRequestAsync_MasterAccountant_DirectApprove_WithDeduction_ExecutesImmediately()
        {
            var (service, db, spClient) = CreateSut();
            spClient.Hotel = new HotelBookingDetailResponse(
                Id: 201,
                UserId: 7,
                HeadId: 88,
                HeadName: "Hotel Head",
                ClientType: "customer",
                Agent: null,
                AgentId: null,
                IsInhouse: false,
                SupplierId: 2,
                SupplierName: "Sup",
                ExpectedSupplierCost: 0m,
                PayableAmount: 180m,
                Profit: 0m,
                Prefix: null,
                GuestName: "Guest",
                CareOf: null,
                Country: "UAE",
                Days: 2,
                CheckInDate: DateTime.UtcNow,
                PaymentMethod: "Wallet",
                BankId: null,
                BankName: null,
                PaymentStatus: "success",
                ProcessingStatus: "confirmed",
                OrderStatus: "confirmed",
                PaymentProof: null,
                CreatedAt: DateTime.UtcNow,
                UpdatedAt: null,
                DocumentNumber: "TXSHOT000201",
                IsDealClosed: false,
                OperationClosed: false);

            var res = await service.CreateRequestAsync(
                new CreateDealCancellationRequest("hotels", 201, "No show penalty", 25m, DirectApprove: true),
                actorUserId: 99,
                isMasterAccountant: true);

            Assert.Equal("Approved", res.Status);
            Assert.Equal("Hotel", res.ServiceType);
            Assert.Equal(25m, res.AdditionalDeduction);
            Assert.Equal(155m, res.RecreditAmount);
            Assert.Equal(99L, res.ReviewedByUserId);

            var call = Assert.Single(spClient.ExecuteCalls);
            Assert.Equal(("Hotel", 201L, 99L, "No show penalty", 25m), call);
            Assert.Single(await db.DealCancellationRequests.ToListAsync());
        }

        [Fact]
        public async Task CreateRequestAsync_AllOtherSupportedServices_WorkCleanly()
        {
            var (service, _, spClient) = CreateSut();

            spClient.Vfs = new VfsAppointmentDetailResponse(301, 5, null, null, "agent", "Gulf Agent", 44, PayableAmount: 90m, PaymentStatus: "success", ProcessingStatus: "under review", DocumentNumber: "TXSVFS000301");
            spClient.Holiday = new HolidayPackageDetailResponse(302, 5, 11, "Hol Head", "customer", PayableAmount: 400m, PaymentStatus: "success", ProcessingStatus: "processing", DocumentNumber: "TXSHOL000302");
            spClient.Transport = new TransportationDetailResponse(303, 5, 12, "Trn Head", "customer", PayableAmount: 75m, PaymentStatus: "paid", ProcessingStatus: "confirmed", DocumentNumber: "TXSTRN000303");
            spClient.Other = new OtherServiceDetailResponse(304, 5, 13, "Oth Head", "customer", PayableAmount: 55m, PaymentStatus: "success", ProcessingStatus: "pending", DocumentNumber: "TXSOTH000304");

            var vfsRes = await service.CreateRequestAsync(new CreateDealCancellationRequest("vfs", 301, "VFS cancel"), 1, false);
            var holRes = await service.CreateRequestAsync(new CreateDealCancellationRequest("holiday-packages", 302, "Hol cancel"), 1, false);
            var trnRes = await service.CreateRequestAsync(new CreateDealCancellationRequest("transport", 303, "Trn cancel"), 1, false);
            var othRes = await service.CreateRequestAsync(new CreateDealCancellationRequest("other-services", 304, "Oth cancel"), 1, false);

            Assert.Equal("VFS", vfsRes.ServiceType);
            Assert.Equal("agent", vfsRes.ClientType);
            Assert.Equal(44L, vfsRes.AgentId);

            Assert.Equal("Holiday", holRes.ServiceType);
            Assert.Equal("Transport", trnRes.ServiceType);
            Assert.Equal("Other", othRes.ServiceType);
            Assert.Equal(4, await service.GetPendingCountAsync());
        }

        [Fact]
        public async Task ApproveAsync_And_RejectAsync_UpdateStatusAndEnforceRefundCap()
        {
            var (service, db, spClient) = CreateSut();
            spClient.Flight = MakeFlight(id: 501, payable: 120m);

            var pending = await service.CreateRequestAsync(
                new CreateDealCancellationRequest("Flight", 501, "Flight cancelled"),
                actorUserId: 10,
                isMasterAccountant: false);

            // Duplicate pending blocked
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateRequestAsync(new CreateDealCancellationRequest("Flight", 501, "Dup"), 10, false));

            // Add an approved supplier payment of 70 after request creation -> cap for additional deduction is now 120 - 70 = 50
            db.SupplierPayments.Add(SupplierPayment.Create(
                1, 70m, PaymentMethod.Cash, 10, externalReference: "501", serviceType: "Flight", initialStatus: FinancialTransactionStatus.Approved));
            await db.SaveChangesAsync();

            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.ApproveAsync(pending.Id, new ReviewDealCancellationRequest("Too high", 60m), actorUserId: 99));

            var approved = await service.ApproveAsync(
                pending.Id,
                new ReviewDealCancellationRequest("Approved with 15 BHD admin fee", 15m),
                actorUserId: 99);

            Assert.Equal("Approved", approved.Status);
            Assert.Equal(15m, approved.AdditionalDeduction);
            Assert.Single(spClient.ExecuteCalls);

            // Cannot reject or re-approve an already approved request
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RejectAsync(pending.Id, new ReviewDealCancellationRequest("Late reject"), 99));

            // Test Reject flow & subsequent re-request
            spClient.Flight = MakeFlight(id: 502, payable: 100m);
            var req2 = await service.CreateRequestAsync(new CreateDealCancellationRequest("Flight", 502, "First try"), 10, false);
            var rejected = await service.RejectAsync(req2.Id, new ReviewDealCancellationRequest("Need airline confirmation first"), 99);
            Assert.Equal("Rejected", rejected.Status);
            Assert.Single(spClient.ExecuteCalls); // Still 1 from earlier approval

            var req3 = await service.CreateRequestAsync(new CreateDealCancellationRequest("Flight", 502, "Airline confirmed cancel"), 10, false);
            Assert.Equal("Pending", req3.Status);
        }

        [Theory]
        [InlineData("success")]
        [InlineData("completed")]
        public async Task CreateRequestAsync_OpenFlightWithSuccessOrCompletedStatus_IsAllowed(string flightStatus)
        {
            var (service, _, spClient) = CreateSut();
            spClient.Flight = MakeFlight(id: 701, payable: 150m, processingStatus: flightStatus, isDealClosed: false, operationClosed: false);

            var res = await service.CreateRequestAsync(
                new CreateDealCancellationRequest("flights", 701, "Open flight cancelled"),
                actorUserId: 10,
                isMasterAccountant: false);

            Assert.Equal("Pending", res.Status);
            Assert.Equal("Flight", res.ServiceType);
        }

        [Fact]
        public async Task CreateRequestAsync_ClosedOrAlreadyCancelledBooking_IsBlocked()
        {
            var (service, _, spClient) = CreateSut();
            spClient.Flight = MakeFlight(id: 601, payable: 100m, isDealClosed: true);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateRequestAsync(new CreateDealCancellationRequest("Flight", 601), 1, true));

            spClient.Flight = MakeFlight(id: 602, payable: 100m, processingStatus: "Deal Cancelled");

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateRequestAsync(new CreateDealCancellationRequest("Flight", 602), 1, true));
        }

        private sealed class FakeDealCancelOperationalPortalClient : IOperationalPortalClient
        {
            private readonly DealCancellationListResponse? _response;
            public string? LastStatus { get; private set; }
            public string? LastServiceType { get; private set; }
            public DateTime? LastStartDate { get; private set; }
            public DateTime? LastEndDate { get; private set; }

            public FakeDealCancelOperationalPortalClient(DealCancellationListResponse? response)
            {
                _response = response;
            }

            public Task SyncStaffAsync(string name, string email, string? password, string userType, List<string>? permissions, bool isActive, CancellationToken ct)
                => Task.CompletedTask;
            public Task<IEnumerable<OperationalUserResponse>> GetOperationalUsersAsync(CancellationToken ct)
                => Task.FromResult<IEnumerable<OperationalUserResponse>>(Array.Empty<OperationalUserResponse>());
            public Task ToggleOperationalUserStatusAsync(long id, bool isActive, CancellationToken ct)
                => Task.CompletedTask;
            public Task ResetOperationalUserPasswordAsync(long id, string newPassword, CancellationToken ct)
                => Task.CompletedTask;
            public Task UpdateOperationalUserEmailAsync(long id, string newEmail, CancellationToken ct)
                => Task.CompletedTask;
            public Task<IEnumerable<Contracts.Staff.WorkloadLimitResponse>> GetWorkloadLimitsAsync(CancellationToken ct)
                => Task.FromResult<IEnumerable<Contracts.Staff.WorkloadLimitResponse>>(Array.Empty<Contracts.Staff.WorkloadLimitResponse>());
            public Task UpdateWorkloadLimitsAsync(Contracts.Staff.UpdateWorkloadLimitsBatchRequest request, CancellationToken ct)
                => Task.CompletedTask;

            public Task<DealCancellationListResponse?> GetDealCancellationsAsync(
                string? status = null,
                string? serviceType = "Visa",
                string? search = null,
                DateTime? startDate = null,
                DateTime? endDate = null,
                int page = 1,
                int pageSize = 250,
                CancellationToken ct = default)
            {
                LastStatus = status;
                LastServiceType = serviceType;
                LastStartDate = startDate;
                LastEndDate = endDate;
                return Task.FromResult(_response);
            }
        }

        [Fact]
        public async Task GetListAsync_MergesOperationsVisaItemsAsReadOnly_AndSortsApprovedByReviewedAtDesc()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"DealCancelMerge_{Guid.NewGuid()}")
                .Options;
            await using var db = new AccountsDbContext(options);

            db.DealCancellationRequests.AddRange(
                new DealCancellationRequest
                {
                    Id = 1,
                    ServiceType = "VFS",
                    EntityId = 52,
                    DocumentNumber = "TXSVFS833758",
                    ClientType = "customer",
                    HeadId = 640,
                    RecipientName = "Customer A",
                    PayableAmount = 100m,
                    ApprovedSupplierCost = 20m,
                    AdditionalDeduction = 0m,
                    RecreditAmount = 80m,
                    Status = "Approved",
                    RequestedByUserId = 4,
                    RequestedByName = "ZAHEES",
                    RequestedAt = new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc),
                    ReviewedByUserId = 9,
                    ReviewedByName = "SHAYYAN",
                    ReviewedAt = new DateTime(2026, 12, 31, 15, 0, 0, DateTimeKind.Utc)
                },
                new DealCancellationRequest
                {
                    Id = 2,
                    ServiceType = "Flight",
                    EntityId = 10,
                    DocumentNumber = "TXSFLT000010",
                    ClientType = "customer",
                    HeadId = 641,
                    RecipientName = "Customer B",
                    PayableAmount = 200m,
                    ApprovedSupplierCost = 0m,
                    AdditionalDeduction = 0m,
                    RecreditAmount = 200m,
                    Status = "Approved",
                    RequestedByUserId = 4,
                    RequestedByName = "ZAHEES",
                    RequestedAt = new DateTime(2027, 1, 1, 9, 0, 0, DateTimeKind.Utc),
                    ReviewedByUserId = 9,
                    ReviewedByName = "SHAYYAN",
                    ReviewedAt = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc)
                });
            await db.SaveChangesAsync();

            var opsList = new DealCancellationListResponse(
                Items: new List<DealCancellationResponse>
                {
                    new(
                        Id: 20094,
                        ServiceType: "Visa",
                        EntityId: 32707,
                        DocumentNumber: "TXSVISA1000024",
                        ClientType: "customer",
                        HeadId: 901,
                        AgentId: null,
                        RecipientName: "Visa Client",
                        SalesmanName: "SHARAF",
                        PayableAmount: 15m,
                        ApprovedSupplierCost: 7m,
                        AdditionalDeduction: 0m,
                        RecreditAmount: 8m,
                        Reason: "Cancelled",
                        Status: "Approved",
                        RequestedByUserId: 2,
                        RequestedByName: "SHAMJAD",
                        RequestedAt: new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc),
                        ReviewedByUserId: 1,
                        ReviewedByName: "Admin",
                        ReviewedAt: new DateTime(2027, 1, 2, 14, 35, 0, DateTimeKind.Utc),
                        ReviewNote: null)
                },
                TotalCount: 1,
                Page: 1,
                PageSize: 250,
                Summary: new DealCancellationSummaryCounts(PendingCount: 1, PendingTotalAmount: 10m, ApprovedCount: 99, RejectedCount: 4));

            var opsClient = new FakeDealCancelOperationalPortalClient(opsList);
            var service = new DealCancellationService(db, new RecordingDealCancelSalesPortalClient(), opsClient);

            var res = await service.GetListAsync(status: "Approved", page: 1, pageSize: 250);

            Assert.Equal("Visa", opsClient.LastServiceType);
            Assert.Equal(3, res.TotalCount);
            Assert.Equal(3, res.Items.Count);
            Assert.Equal(101, res.Summary.ApprovedCount);
            Assert.Equal(1, res.Summary.PendingCount);
            Assert.Equal(4, res.Summary.RejectedCount);

            // Ordered by ReviewedAt desc: Visa (2027-01-02) comes first despite older RequestedAt (2026-12-20)
            Assert.Equal("TXSVISA1000024", res.Items[0].DocumentNumber);
            Assert.True(res.Items[0].IsReadOnly);
            Assert.Equal("operations", res.Items[0].SourcePortal);

            Assert.Equal("TXSFLT000010", res.Items[1].DocumentNumber);
            Assert.False(res.Items[1].IsReadOnly);
            Assert.Equal("accounts", res.Items[1].SourcePortal);
            Assert.Equal("TXSVFS833758", res.Items[2].DocumentNumber);
        }
    }
}
