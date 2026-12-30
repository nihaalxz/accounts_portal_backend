using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.HeadDiscounts;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class HeadDiscountTests
    {
        private sealed class DirectTransactionalExecutor : ITransactionalExecutor
        {
            public bool HasActiveTransaction => false;
            public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
                => action(cancellationToken);
        }

        private sealed class SequentialDocGenerator : IDocumentNumberGenerator
        {
            private int _seq;
            public Task<string> GenerateDocumentNumberAsync(string prefix, string sequenceName, CancellationToken ct = default)
                => Task.FromResult($"{prefix}{++_seq:00000}");
        }

        private sealed class InMemoryIdempotencyStore : IIdempotencyRecoveryStore
        {
            private readonly Dictionary<string, IdempotencyRecord> _records = new();
            public Task<IdempotencyRecord?> GetRecordAsync(string id, CancellationToken cancellationToken)
                => Task.FromResult(_records.TryGetValue(id, out var rec) ? rec : null);

            public Task CreatePendingRecordAsync(string id, string scope, string key, string requestHash, string payload, CancellationToken cancellationToken)
            {
                _records[id] = new IdempotencyRecord { Id = id, Scope = scope, Key = key, Status = "pending" };
                return Task.CompletedTask;
            }

            public Task CompleteRecordAsync(string id, int statusCode, string body, CancellationToken cancellationToken)
            {
                if (_records.TryGetValue(id, out var rec))
                {
                    rec.Status = "completed";
                    rec.ResponseBody = body;
                }
                return Task.CompletedTask;
            }

            public Task RemovePendingRecordAsync(string id, CancellationToken cancellationToken)
            {
                _records.Remove(id);
                return Task.CompletedTask;
            }
        }

        private sealed class NoOpLedgerNotificationService : ILedgerNotificationService
        {
            public Task PublishLedgerChangedAsync(string referenceType, string referenceId, long? headId = null, long? agentId = null, long? supplierId = null, CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            public Task PublishLedgerChangedTargetsAsync(string referenceType, string referenceId, IEnumerable<LedgerTarget> targets, CancellationToken cancellationToken = default)
                => Task.CompletedTask;
        }

        private sealed class HeadDiscountSalesPortalClient : FakeSalesPortalClient, ISalesPortalClient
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

        private static (AccountsDbContext Db, HeadDiscountService Service, HeadDiscountSalesPortalClient SalesClient, DbContextOptions<AccountsDbContext> Options) CreateSut()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"HeadDiscountTests_{Guid.NewGuid()}")
                .Options;
            var db = new AccountsDbContext(options);

            db.Users.AddRange(
                new AccountsUser { Id = 1, Name = "Master One", Email = "master@texas.com", UserType = "master_accountant" },
                new AccountsUser { Id = 2, Name = "Accountant Two", Email = "acc@texas.com", UserType = "Accounts" }
            );
            db.Agents.Add(new Agent { Id = 10, FirstName = "Gulf", LastName = "Travels" });
            db.SaveChanges();

            var salesClient = new HeadDiscountSalesPortalClient();
            salesClient.Heads[55] = new HeadDetailResponse(
                Id: 55,
                FirstName: "Ali",
                LastName: "Hassan",
                Email: "ali@example.com",
                MobileNo: "+97300001111",
                Nationality: "BH",
                Type: "customer",
                Status: "active",
                Wallet: 0m,
                Address: null,
                CreatedAt: DateTime.UtcNow
            );

            var service = new HeadDiscountService(
                db,
                new DirectTransactionalExecutor(),
                new SequentialDocGenerator(),
                new InMemoryIdempotencyStore(),
                new NoOpLedgerNotificationService(),
                salesClient);

            return (db, service, salesClient, options);
        }

        [Fact]
        public async Task CreateAsync_ByMasterAccountant_ForAgent_AutoApprovesAndCreditsAgentWallet()
        {
            var (db, service, _, _) = CreateSut();

            var res = await service.CreateAsync(new CreateHeadDiscountRequest(
                RecipientType: "agent",
                RecipientId: 10,
                Amount: 45.500m,
                Description: "Loyalty fee waiver",
                Reference: "DISC-01"
            ), actorUserId: 1, idempotencyKey: "k-master-agent-1");

            Assert.Equal("approved", res.Status);
            Assert.Equal(45.500m, res.Amount);
            Assert.Equal("agent", res.RecipientType);
            Assert.Equal(1L, res.ApprovedByUserId);

            var agent = await db.Agents.FirstAsync(a => a.Id == 10);
            Assert.Equal(45.500m, agent.Wallet);
            Assert.Empty(db.OutboxMessages);
        }

        [Fact]
        public async Task CreateAsync_ByNormalAccountant_ForHead_CreatesPendingThenApprovesToOutbox()
        {
            var (db, service, _, _) = CreateSut();

            var created = await service.CreateAsync(new CreateHeadDiscountRequest(
                RecipientType: "head",
                RecipientId: 55,
                Amount: 25m,
                Description: "Goodwill discount"
            ), actorUserId: 2, idempotencyKey: "k-norm-head-1");

            Assert.Equal("pending", created.Status);
            Assert.Empty(db.OutboxMessages);

            var approved = await service.ApproveAsync(created.Id, actorUserId: 1, idempotencyKey: "k-app-1", rowVersion: created.RowVersion);
            Assert.Equal("approved", approved.Status);
            Assert.Equal(1L, approved.ApprovedByUserId);

            var outbox = await db.OutboxMessages.SingleAsync();
            Assert.Equal("CreditHeadWallet", outbox.MessageType);
            Assert.Equal("HeadDiscount", outbox.AggregateType);
            using var doc = JsonDocument.Parse(outbox.Payload);
            Assert.Equal(55L, doc.RootElement.GetProperty("HeadId").GetInt64());
            Assert.Equal(25m, doc.RootElement.GetProperty("Amount").GetDecimal());
            Assert.Contains(created.DocumentNumber, doc.RootElement.GetProperty("Reason").GetString());
        }

        [Fact]
        public async Task RejectAsync_TransitionsToRejectedAndNeverCreditsWalletOrOutbox()
        {
            var (db, service, _, _) = CreateSut();

            var created = await service.CreateAsync(new CreateHeadDiscountRequest(
                RecipientType: "agent",
                RecipientId: 10,
                Amount: 15m,
                Description: "Duplicate request"
            ), actorUserId: 2, idempotencyKey: "k-norm-rej");

            var rejected = await service.RejectAsync(created.Id, actorUserId: 1, reason: "Not approved by management");

            Assert.Equal("rejected", rejected.Status);
            Assert.Equal("Not approved by management", rejected.RejectionReason);
            var agent = await db.Agents.FirstAsync(a => a.Id == 10);
            Assert.Equal(0m, agent.Wallet);
            Assert.Empty(db.OutboxMessages);
        }

        [Fact]
        public async Task GetHeadLedgerAsync_IncludesApprovedDiscountAndDeduplicatesMirroredSalesPortalRow()
        {
            var (db, service, salesClient, options) = CreateSut();

            var created = await service.CreateAsync(new CreateHeadDiscountRequest(
                RecipientType: "head",
                RecipientId: 55,
                Amount: 30m,
                Description: "VIP discount"
            ), actorUserId: 1, idempotencyKey: "k-ledger-1");

            // Simulate mirrored row created in Sales Portal head_ledgers after outbox delivery
            salesClient.HeadLedgers[55] = new List<HeadLedgerEntryResponse>
            {
                new HeadLedgerEntryResponse(
                    Id: 9001,
                    Type: "discount",
                    Description: $"Discount {created.DocumentNumber}: VIP discount",
                    Debit: 0m,
                    Credit: 30m,
                    Balance: 30m,
                    CreatedAt: DateTime.UtcNow,
                    PaymentMethod: "Discount")
            };

            var dbFactory = new TestDbContextFactory(options);
            var salesEntries = new SalesEntriesService(dbFactory, salesClient, null!, null!, null!);

            var ledger = await salesEntries.GetHeadLedgerAsync(55, type: null, page: 1, pageSize: 50);

            var discountRow = Assert.Single(ledger.Items, r => r.Type == "discount");
            Assert.Equal("Discount", discountRow.PaymentMethod);
            Assert.Equal(30m, discountRow.Credit);
            Assert.Equal(0m, discountRow.Debit);
        }

        [Fact]
        public async Task OperationalProfitAndLoss_IncludesApprovedHeadDiscountsInOperatingExpenses()
        {
            var (db, service, salesClient, _) = CreateSut();
            var reportingService = new ReportingService(db, salesClient);

            await service.CreateAsync(new CreateHeadDiscountRequest(
                RecipientType: "head",
                RecipientId: 55,
                Amount: 40m,
                Description: "Customer fee discount"
            ), actorUserId: 1, idempotencyKey: "k-pnl-approved");

            // Pending discount should NOT affect P&L
            await service.CreateAsync(new CreateHeadDiscountRequest(
                RecipientType: "agent",
                RecipientId: 10,
                Amount: 99m,
                Description: "Pending unapproved discount"
            ), actorUserId: 2, idempotencyKey: "k-pnl-pending");

            var bahrainDate = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, BahrainTime.TimeZone).Date;

            var pnl = await reportingService.GetOperationalProfitAndLossAsync(
                startDate: bahrainDate,
                endDate: bahrainDate,
                dealStatus: null,
                salesmanId: null,
                cancellationToken: default);

            var discountItem = Assert.Single(pnl.ExpenseItems, i => i.CategoryName == "Customer & Agent Discounts");
            Assert.Equal(40m, discountItem.TotalAmount);
            Assert.Equal(40m, pnl.TotalApprovedExpenses);
            Assert.Equal(40m, pnl.TotalOperatingExpenses);
            Assert.Equal(-40m, pnl.NetProfit);
        }
    }
}
