using System;
using System.Collections.Generic;
using System.Reflection;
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
    public class ReturnProfitSyncTests
    {
        private sealed class RecordingSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
        {
            public decimal SaleAmount { get; set; } = 100.000m;
            public string ResolvedBookingId { get; set; } = "54";
            public string ResolvedDocumentNumber { get; set; } = "TXSHOTL454241";
            public List<(string? ServiceType, string? ExternalRef)> RefreshedProfitCalls { get; } = new();

            Task<(string? BookingId, string? DocumentNumber)> ISalesPortalClient.ResolveBookingRefAsync(string? serviceType, string externalReference, CancellationToken ct)
                => Task.FromResult<(string?, string?)>((ResolvedBookingId, ResolvedDocumentNumber));

            Task<decimal> ISalesPortalClient.GetServiceSaleAmountAsync(string serviceType, string serviceId, CancellationToken cancellationToken)
                => Task.FromResult(SaleAmount);

            Task ISalesPortalClient.NotifySupplierPaymentApprovedAsync(string? serviceType, string? externalReference, CancellationToken cancellationToken)
            {
                RefreshedProfitCalls.Add((serviceType, externalReference));
                return Task.CompletedTask;
            }
        }

        private static AccountsDbContext CreateDb()
        {
            var opts = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase("ReturnProfitSync_" + Guid.NewGuid().ToString("N"))
                .Options;
            return new AccountsDbContext(opts);
        }

        private sealed class DirectExecutor : ITransactionalExecutor
        {
            public bool HasActiveTransaction => false;

            public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
                => action(cancellationToken);
        }

        public class NoOpAsyncProxy<T> : DispatchProxy where T : class
        {
            public static T Create() => Create<T, NoOpAsyncProxy<T>>();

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

        private static SettlementApprovalService CreateApprovalService(AccountsDbContext db, RecordingSalesPortalClient client)
            => new(
                db,
                new DirectExecutor(),
                client,
                NoOpAsyncProxy<IAccountingPostingService>.Create(),
                NoOpAsyncProxy<IAccountingMappingProvider>.Create(),
                NoOpAsyncProxy<ILedgerNotificationService>.Create(),
                NoOpAsyncProxy<IWalletNotificationService>.Create(),
                NoOpAsyncProxy<IOutstandingNotificationService>.Create());

        [Fact]
        public async Task ApprovePurchaseReturnAsync_NotifiesSalesPortalToRefreshProfit()
        {
            using var db = CreateDb();
            var user = new AccountsUser { Name = "Master", Email = "m@test.local", PasswordHash = "hash", UserType = "master_accountant", IsActive = true };
            var supplier = new Supplier { Name = "Airline Sup", Code = "AIR1", IsVerified = true };
            db.Users.Add(user);
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();

            var payment = SupplierPayment.Create(
                supplierId: supplier.Id,
                amount: 90.000m,
                paymentMethod: PaymentMethod.Wallet,
                requestedByUserId: user.Id,
                referenceNumber: "TXSFLT001201",
                externalReference: "TXSFLT001201",
                serviceType: "Flight",
                description: "Payment");
            payment.Approve(user.Id);
            db.SupplierPayments.Add(payment);

            var pr = PurchaseReturn.Create(
                supplierId: supplier.Id,
                originalPurchaseReference: "TXSFLT001201",
                amount: 80.000m,
                reason: "Partial supplier refund",
                requestedByUserId: user.Id,
                destinationType: "supplier_wallet",
                serviceType: "Flight",
                externalReference: "TXSFLT001201");
            db.PurchaseReturns.Add(pr);
            await db.SaveChangesAsync();

            var salesClient = new RecordingSalesPortalClient();
            var service = CreateApprovalService(db, salesClient);

            var res = await service.ApprovePurchaseReturnAsync(pr.Id, user.Id, null, CancellationToken.None);

            Assert.Equal("Approved", res.Status);
            Assert.Single(salesClient.RefreshedProfitCalls);
            Assert.Equal(("Flight", "TXSFLT001201"), salesClient.RefreshedProfitCalls[0]);
        }

        [Fact]
        public async Task ApproveSalesReturnAsync_NotifiesSalesPortalToRefreshProfit()
        {
            using var db = CreateDb();
            var user = new AccountsUser { Name = "Master", Email = "m@test.local", PasswordHash = "hash", UserType = "master_accountant", IsActive = true };
            var supplier = new Supplier { Name = "Airline Sup", Code = "AIR1", IsVerified = true };
            var agent = new Agent { FirstName = "Agent", LastName = "One" };
            db.Users.Add(user);
            db.Suppliers.Add(supplier);
            db.Agents.Add(agent);
            await db.SaveChangesAsync();

            var pr = PurchaseReturn.Create(
                supplierId: supplier.Id,
                originalPurchaseReference: "TXSFLT001201",
                amount: 80.000m,
                reason: "Supplier refund",
                requestedByUserId: user.Id,
                destinationType: "supplier_wallet",
                serviceType: "Flight",
                externalReference: "TXSFLT001201");
            pr.Approve(user.Id);
            db.PurchaseReturns.Add(pr);

            var sr = SalesReturn.Create(
                recipientType: RecipientType.Agent,
                recipientId: agent.Id,
                originalSaleReference: "TXSFLT001201",
                amount: 70.000m,
                reason: "Customer refund",
                requestedByUserId: user.Id,
                sourceType: "wallet",
                serviceType: "Flight",
                externalReference: "TXSFLT001201");
            db.SalesReturns.Add(sr);
            await db.SaveChangesAsync();

            var salesClient = new RecordingSalesPortalClient { SaleAmount = 100.000m };
            var service = CreateApprovalService(db, salesClient);

            var res = await service.ApproveSalesReturnAsync(sr.Id, user.Id, null, CancellationToken.None);

            Assert.Equal("Approved", res.Status);
            Assert.Single(salesClient.RefreshedProfitCalls);
            Assert.Equal(("Flight", "TXSFLT001201"), salesClient.RefreshedProfitCalls[0]);
        }

        [Fact]
        public async Task BookingReturnQueryHelper_ResolvesNumericIdAndDocNumber_AndSumsOnlyApprovedReturns()
        {
            using var db = CreateDb();

            var sp = SupplierPayment.Create(
                supplierId: 1,
                amount: 90.000m,
                paymentMethod: PaymentMethod.Wallet,
                requestedByUserId: 1,
                referenceNumber: "TXSHOTL454241",
                externalReference: "54",
                serviceType: "Hotel",
                description: "Hotel payment");
            sp.Approve(1);
            db.SupplierPayments.Add(sp);

            var prApproved = PurchaseReturn.Create(1, "TXSHOTL454241", 80.000m, "Approved PR", 1, serviceType: "Hotel", externalReference: "TXSHOTL454241");
            prApproved.Approve(1);
            var prPending = PurchaseReturn.Create(1, "TXSHOTL454241", 5.000m, "Pending PR", 1, serviceType: "Hotel", externalReference: "TXSHOTL454241");
            db.PurchaseReturns.AddRange(prApproved, prPending);

            var sr1 = SalesReturn.Create(RecipientType.Head, 10, "TXSHOTL454241", 40.000m, "SR 1", 1, serviceType: "Hotel", externalReference: "TXSHOTL454241");
            sr1.Approve(1);
            var sr2 = SalesReturn.Create(RecipientType.Head, 10, "TXSHOTL454241", 30.000m, "SR 2", 1, serviceType: "Hotel", externalReference: "TXSHOTL454241");
            sr2.Approve(1);
            var srPending = SalesReturn.Create(RecipientType.Head, 10, "TXSHOTL454241", 99.000m, "Pending SR", 1, serviceType: "Hotel", externalReference: "TXSHOTL454241");
            db.SalesReturns.AddRange(sr1, sr2, srPending);

            await db.SaveChangesAsync();

            var salesClient = new RecordingSalesPortalClient
            {
                ResolvedBookingId = "54",
                ResolvedDocumentNumber = "TXSHOTL454241"
            };

            var paymentSummary = await BookingReturnQueryHelper.GetBookingSupplierPaymentsSummaryAsync(db, salesClient, "Hotel", "54");
            Assert.Equal(10.000m, paymentSummary.ApprovedTotal); // 90 - 80 approved PR

            var checkByNumericId = await BookingReturnQueryHelper.CheckReturnsAsync(db, salesClient, "Hotel", "54");
            Assert.True(checkByNumericId.HasSalesReturn);
            Assert.Equal(70.000m, checkByNumericId.SalesReturnAmount); // 40 + 30 approved only
            Assert.True(checkByNumericId.HasPurchaseReturn);
            Assert.Equal(80.000m, checkByNumericId.PurchaseReturnAmount);

            var paymentSummaryByDoc = await BookingReturnQueryHelper.GetBookingSupplierPaymentsSummaryAsync(db, salesClient, "Hotel", "TXSHOTL454241");
            Assert.Equal(10.000m, paymentSummaryByDoc.ApprovedTotal);
        }
    }
}
