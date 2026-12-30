using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class HeadLedgerSupplierCostTests
    {
        private sealed class LedgerSupplierCostSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
        {
            public Dictionary<long, HeadDetailResponse> Heads { get; } = new();
            public Dictionary<long, List<HeadLedgerEntryResponse>> HeadLedgers { get; } = new();

            Task<HeadDetailResponse?> ISalesPortalClient.GetHeadByIdAsync(long id, CancellationToken ct)
                => Task.FromResult(Heads.TryGetValue(id, out var h) ? h : null);

            Task<PagedResponse<HeadLedgerEntryResponse>> ISalesPortalClient.GetHeadLedgerAsync(long headId, string? type, int page, int pageSize, CancellationToken ct)
            {
                var items = HeadLedgers.TryGetValue(headId, out var list) ? list : new List<HeadLedgerEntryResponse>();
                return Task.FromResult(PagedResponse<HeadLedgerEntryResponse>.Create(items, items.Count, page, pageSize));
            }
        }

        [Fact]
        public async Task GetHeadLedgerAsync_EnrichesIndividualApprovedSupplierCost_AndIsolatesServicesAndStatuses()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"HeadLedgerSupCostTests_{Guid.NewGuid()}")
                .Options;
            var dbFactory = new TestDbContextFactory(options);

            using (var db = dbFactory.CreateDbContext())
            {
                // Flight #12 matched by DocumentNumber ("TXSFLT-00012") - Approved
                db.SupplierPayments.Add(SupplierPayment.Create(
                    supplierId: 1,
                    amount: 85.250m,
                    paymentMethod: PaymentMethod.Bank,
                    requestedByUserId: 1,
                    externalReference: "TXSFLT-00012",
                    serviceType: "flight_booking",
                    initialStatus: FinancialTransactionStatus.Approved));

                // Flight #12 Pending payment - must be excluded
                db.SupplierPayments.Add(SupplierPayment.Create(
                    supplierId: 1,
                    amount: 999m,
                    paymentMethod: PaymentMethod.Bank,
                    requestedByUserId: 1,
                    externalReference: "12",
                    serviceType: "flight",
                    initialStatus: FinancialTransactionStatus.Pending));

                // Visa #12 Supplier payment by numeric ID - Approved
                db.SupplierPayments.Add(SupplierPayment.Create(
                    supplierId: 2,
                    amount: 30m,
                    paymentMethod: PaymentMethod.Bank,
                    requestedByUserId: 1,
                    externalReference: "12",
                    serviceType: "visa_application",
                    initialStatus: FinancialTransactionStatus.Approved));

                // Visa #12 Government Fee payment by numeric ID - Approved
                db.SupplierPayments.Add(SupplierPayment.Create(
                    supplierId: 3,
                    amount: 12m,
                    paymentMethod: PaymentMethod.Cash,
                    requestedByUserId: 1,
                    externalReference: "12",
                    serviceType: "Government Fee",
                    initialStatus: FinancialTransactionStatus.Approved));

                // Visa #12 Cancelled payment - must be excluded
                db.SupplierPayments.Add(SupplierPayment.Create(
                    supplierId: 2,
                    amount: 50m,
                    paymentMethod: PaymentMethod.Bank,
                    requestedByUserId: 1,
                    externalReference: "TXSVISA-00012",
                    serviceType: "visa",
                    initialStatus: FinancialTransactionStatus.Cancelled));

                await db.SaveChangesAsync();
            }

            var salesClient = new LedgerSupplierCostSalesPortalClient();
            salesClient.Heads[77] = new HeadDetailResponse(
                Id: 77,
                FirstName: "Sara",
                LastName: "Ahmed",
                Email: "sara@example.com",
                MobileNo: "+97300002222",
                Nationality: "BH",
                Type: "customer",
                Status: "active",
                Wallet: 0m,
                Address: null,
                CreatedAt: DateTime.UtcNow
            );
            salesClient.HeadLedgers[77] = new List<HeadLedgerEntryResponse>
            {
                new HeadLedgerEntryResponse(
                    Id: 1,
                    Type: "flight_booking",
                    Description: "Flight Booking #12",
                    Debit: 120m,
                    Credit: 0m,
                    Balance: -120m,
                    CreatedAt: new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
                    PaymentMethod: "wallet",
                    ServiceId: 12,
                    ProcessingStatus: "confirmed",
                    IsDealClosed: true,
                    DocumentNumber: "TXSFLT-00012"),
                new HeadLedgerEntryResponse(
                    Id: 2,
                    Type: "visa_application",
                    Description: "Visa Application #12",
                    Debit: 65m,
                    Credit: 0m,
                    Balance: -65m,
                    CreatedAt: new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc),
                    PaymentMethod: "wallet",
                    ServiceId: 12,
                    ProcessingStatus: "approved",
                    IsDealClosed: false,
                    DocumentNumber: "TXSVISA-00012"),
                new HeadLedgerEntryResponse(
                    Id: 3,
                    Type: "visa_application_payable_adjustment",
                    Description: "Visa #12 Payable Adjustment",
                    Debit: 5m,
                    Credit: 0m,
                    Balance: -5m,
                    CreatedAt: new DateTime(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc),
                    PaymentMethod: "wallet",
                    ServiceId: 12,
                    DocumentNumber: "TXSVISA-00012"),
                new HeadLedgerEntryResponse(
                    Id: 4,
                    Type: "hotel_booking",
                    Description: "Hotel Booking #99 (Unpaid to supplier)",
                    Debit: 80m,
                    Credit: 0m,
                    Balance: -80m,
                    CreatedAt: new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc),
                    PaymentMethod: "wallet",
                    ServiceId: 99,
                    DocumentNumber: "TXSHOTL-00099"),
                new HeadLedgerEntryResponse(
                    Id: 5,
                    Type: "receipt",
                    Description: "Receipt #TXSRCPT-001",
                    Debit: 0m,
                    Credit: 270m,
                    Balance: 270m,
                    CreatedAt: new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc),
                    PaymentMethod: "cash")
            };

            var service = new SalesEntriesService(dbFactory, salesClient, null!, null!, null!);
            var ledger = await service.GetHeadLedgerAsync(77, type: null, page: 1, pageSize: 50);

            var flightRow = Assert.Single(ledger.Items, r => r.Type == "flight_booking");
            var visaRow = Assert.Single(ledger.Items, r => r.Type == "visa_application");
            var adjRow = Assert.Single(ledger.Items, r => r.Type == "visa_application_payable_adjustment");
            var hotelRow = Assert.Single(ledger.Items, r => r.Type == "hotel_booking");
            var receiptRow = Assert.Single(ledger.Items, r => r.Type == "receipt");

            Assert.Equal(85.250m, flightRow.ApprovedSupplierCost);
            Assert.Equal(42m, visaRow.ApprovedSupplierCost); // 30m supplier + 12m Govt Fee (excludes cancelled 50m)
            Assert.Null(adjRow.ApprovedSupplierCost); // adjustment row must not double-count Visa #12
            Assert.Equal(0m, hotelRow.ApprovedSupplierCost); // booking with no approved payments = 0m
            Assert.Null(receiptRow.ApprovedSupplierCost); // non-booking row = null
        }
    }
}
