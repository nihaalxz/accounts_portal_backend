using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TexasAccountsPortal.Application.Features.Documents.Builders;
using TexasAccountsPortal.Application.Features.Documents.Models;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Disputes;
using TexasAccountsPortal.Contracts.JournalEntries;
using TexasAccountsPortal.Contracts.Notifications;
using TexasAccountsPortal.Contracts.Reporting;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class PartyTransferJournalBankCashTests
    {
        private static AccountsDbContext CreateInMemoryDb()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase($"PartyTransferBankCash_{Guid.NewGuid()}")
                .Options;
            return new AccountsDbContext(options);
        }

        private static JournalEntryService CreateJournalService(AccountsDbContext db, ISalesPortalClient? salesClient = null)
        {
            var client = salesClient ?? new StubSalesPortalClient();
            var walletNotif = new NoOpWalletNotificationService();
            var localWallet = new LocalWalletService(db, walletNotif);
            var walletTransfer = new WalletTransferService(localWallet, new StubSalesPortalWalletService());
            var finTxService = new FinancialTransactionService(db, client);
            var partyTransfer = new NoOpPartyTransferService();
            var txExecutor = new PassthroughTransactionalExecutor();
            var idempotency = new NullIdempotencyStore();
            var docGen = new SequentialDocNumberGenerator();

            return new JournalEntryService(
                db,
                partyTransfer,
                walletTransfer,
                finTxService,
                client,
                txExecutor,
                idempotency,
                docGen);
        }

        [Fact]
        public async Task CreateAsync_BankToCash_UpdatesBalancesLogsContraAndAppearsInBothStatements()
        {
            using var db = CreateInMemoryDb();

            var master = new AccountsUser { Id = 1, Name = "Master User", Email = "master@test.com", UserType = "master_accountant" };
            var bank = new Bank { Id = 1, BankName = "BBK Main", AccountNumber = "BBK-001", IsActive = true };
            bank.InitializeBalance(500.000m);
            var cash = new Account { Id = 1, Name = "Main Cash Drawer", Type = AccountType.Cash, LedgerType = LedgerType.Asset, IsActive = true };
            cash.InitializeBalance(100.000m);

            db.Users.Add(master);
            db.Banks.Add(bank);
            db.Accounts.Add(cash);
            await db.SaveChangesAsync();

            var service = CreateJournalService(db);

            var result = await service.CreateAsync(
                new CreateJournalEntryRequest("bank", 1, "cash", 1, 150.000m, "Cash replenishment"),
                actorUserId: 1,
                CancellationToken.None);

            Assert.Equal("approved", result.Status);
            Assert.Equal("bank", result.DebitPartyType);
            Assert.Equal("cash", result.CreditPartyType);
            Assert.Equal("BBK Main (BBK-001)", result.DebitPartyName);
            Assert.Equal("Main Cash Drawer", result.CreditPartyName);
            Assert.Equal(350.000m, bank.CurrentBalance);
            Assert.Equal(250.000m, cash.CurrentBalance);

            var tx = Assert.Single(db.Transactions.ToList());
            Assert.Equal(FinancialTransactionType.Contra, tx.TransactionType);
            Assert.Equal(TransactionReferenceType.Transfer, tx.ReferenceType);
            Assert.Equal(result.JournalNumber, tx.ReferenceId);
            Assert.Equal(1L, tx.SourceBankId);
            Assert.Equal(1L, tx.DestinationAccountId);
            Assert.Equal(250.000m, tx.BalanceAfter);
            Assert.Equal(FinancialTransactionStatus.Approved, tx.Status);

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()));

            var bankStatement = await builder.BuildAsync(new DocumentBuildArgs
            {
                Category = "report",
                Type = "bank-statement",
                EntityId = 1,
                QueryParams = new Dictionary<string, string>()
            });
            Assert.NotNull(bankStatement);
            Assert.Equal(2, bankStatement!.Table.Rows.Count); // Opening + transfer
            Assert.Equal("WITHDRAWAL", bankStatement.Table.Rows[1][3]);
            Assert.Equal("150.000", bankStatement.Table.Rows[1][5]); // CREDIT (-)
            Assert.Equal("350.000", bankStatement.Table.Rows[1][6]); // Running balance

            var cashStatement = await builder.BuildAsync(new DocumentBuildArgs
            {
                Category = "report",
                Type = "account-statement",
                EntityId = 1,
                QueryParams = new Dictionary<string, string>()
            });
            Assert.NotNull(cashStatement);
            Assert.Equal(2, cashStatement!.Table.Rows.Count); // Opening + transfer
            Assert.Equal("WITHDRAWAL", cashStatement.Table.Rows[1][3]);
            Assert.Equal("150.000", cashStatement.Table.Rows[1][4]); // DEBIT (+)
            Assert.Equal("250.000", cashStatement.Table.Rows[1][6]); // Running balance

            var list = await service.GetListAsync(CancellationToken.None);
            var listed = Assert.Single(list);
            Assert.Equal("BBK Main (BBK-001)", listed.DebitPartyName);
            Assert.Equal("Main Cash Drawer", listed.CreditPartyName);
        }

        [Fact]
        public async Task CreateAsync_BankToSupplier_UpdatesBankAndSupplierWallet()
        {
            using var db = CreateInMemoryDb();

            db.Users.Add(new AccountsUser { Id = 1, Name = "Master", UserType = "master_accountant" });
            var bank = new Bank { Id = 10, BankName = "NBB Corporate", AccountNumber = "NBB-99", IsActive = true };
            bank.InitializeBalance(500.000m);
            var supplier = new Supplier { Id = 20, Name = "Gulf Air", Code = "GF" };

            db.Banks.Add(bank);
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();

            var service = CreateJournalService(db);

            var result = await service.CreateAsync(
                new CreateJournalEntryRequest("bank", 10, "supplier", 20, 120.000m, "Top up supplier"),
                actorUserId: 1,
                CancellationToken.None);

            Assert.Equal("approved", result.Status);
            Assert.Equal(380.000m, bank.CurrentBalance);
            Assert.Equal(120.000m, supplier.Wallet);

            var tx = Assert.Single(db.Transactions.ToList());
            Assert.Equal(FinancialTransactionType.Outgoing, tx.TransactionType);
            Assert.Equal(PaymentMethod.Bank, tx.PaymentMethod);
            Assert.Equal(10L, tx.SourceBankId);
            Assert.Equal(20L, tx.SupplierId);
            Assert.Equal(RecipientType.Supplier, tx.RecipientType);
            Assert.Equal(380.000m, tx.BalanceAfter);
        }

        [Fact]
        public async Task CreateAsync_AgentToCash_UpdatesAgentAndCashAccount()
        {
            using var db = CreateInMemoryDb();

            db.Users.Add(new AccountsUser { Id = 1, Name = "Master", UserType = "master_accountant" });
            var agent = new Agent { Id = 5, FirstName = "Ali", LastName = "Hassan" };
            agent.CreditWallet(200.000m);
            var cash = new Account { Id = 3, Name = "Petty Cash", Type = AccountType.Cash, LedgerType = LedgerType.Asset, IsActive = true };
            cash.InitializeBalance(50.000m);

            db.Agents.Add(agent);
            db.Accounts.Add(cash);
            await db.SaveChangesAsync();

            var service = CreateJournalService(db);

            var result = await service.CreateAsync(
                new CreateJournalEntryRequest("agent", 5, "cash", 3, 75.000m, "Agent settlement to cash"),
                actorUserId: 1,
                CancellationToken.None);

            Assert.Equal("approved", result.Status);
            Assert.Equal(125.000m, agent.Wallet);
            Assert.Equal(125.000m, cash.CurrentBalance);

            var tx = Assert.Single(db.Transactions.ToList());
            Assert.Equal(FinancialTransactionType.Incoming, tx.TransactionType);
            Assert.Equal(PaymentMethod.Cash, tx.PaymentMethod);
            Assert.Equal(3L, tx.DestinationAccountId);
            Assert.Equal(RecipientType.Agent, tx.RecipientType);
            Assert.Equal(5L, tx.RecipientId);
            Assert.Equal(125.000m, tx.BalanceAfter);
        }

        [Fact]
        public async Task CreateAsync_SupplierToHead_DirectSettlement_CreditsBothAndGeneratesDepositInStatement()
        {
            using var db = CreateInMemoryDb();

            db.Users.Add(new AccountsUser { Id = 1, Name = "Master", UserType = "master_accountant" });
            var supplier = new Supplier { Id = 10, Name = "MAFAS TRAVELS", Code = "MAFAS" };
            supplier.SetInitialWallet(-205.210m);
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();

            var client = new StubSalesPortalClient();
            var walletSpy = new SpySalesPortalWalletService();
            var service = CreateJournalServiceWithWalletSpy(db, client, walletSpy);

            var result = await service.CreateAsync(
                new CreateJournalEntryRequest("supplier", 10, "head", 190, 123.210m, "MAFAZ PAYABLE SETTLED WITH HAKEEM", Journal.EntryModeDirectSettlement),
                actorUserId: 1,
                CancellationToken.None);

            Assert.Equal("approved", result.Status);
            Assert.Equal(Journal.EntryModeDirectSettlement, result.EntryMode);
            Assert.Equal(result.JournalNumber, result.TransferReference);
            Assert.Equal(-82.000m, supplier.Wallet);

            var headCall = Assert.Single(walletSpy.Calls);
            Assert.True(headCall.IsCredit);
            Assert.Equal(190L, headCall.HeadId);
            Assert.Equal(123.210m, headCall.Amount);
            Assert.False(string.IsNullOrWhiteSpace(headCall.IdempotencyKey));

            var txs = db.Transactions.OrderBy(t => t.Id).ToList();
            Assert.Equal(2, txs.Count);
            Assert.All(txs, t => Assert.Equal(FinancialTransactionType.Incoming, t.TransactionType));

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()));
            var statement = await builder.BuildAsync(new DocumentBuildArgs
            {
                Category = "report",
                Type = "supplier-statement",
                EntityId = 10,
                QueryParams = new Dictionary<string, string>()
            });

            Assert.NotNull(statement);
            Assert.Equal("WALLET TRANSFER IN", statement!.Table.Rows[1][2]);
            Assert.Equal("123.210", statement.Table.Rows[1][5]); // DEPOSIT (+)
            Assert.Equal("-", statement.Table.Rows[1][6]);       // USAGE (-)
        }

        [Fact]
        public async Task CreateAsync_SupplierToHead_DirectReversal_DebitsBothAndGeneratesUsageInStatement()
        {
            using var db = CreateInMemoryDb();

            db.Users.Add(new AccountsUser { Id = 1, Name = "Master", UserType = "master_accountant" });
            var supplier = new Supplier { Id = 24, Name = "SABITH", Code = "SABITH" };
            supplier.SetInitialWallet(-10.000m);
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();

            var client = new StubSalesPortalClient();
            var walletSpy = new SpySalesPortalWalletService();
            var service = CreateJournalServiceWithWalletSpy(db, client, walletSpy);

            var result = await service.CreateAsync(
                new CreateJournalEntryRequest("supplier", 24, "head", 380, 35.000m, "Reverse direct settlement", Journal.EntryModeDirectReversal),
                actorUserId: 1,
                CancellationToken.None);

            Assert.Equal("approved", result.Status);
            Assert.Equal(Journal.EntryModeDirectReversal, result.EntryMode);
            Assert.Equal(-45.000m, supplier.Wallet);

            var headCall = Assert.Single(walletSpy.Calls);
            Assert.False(headCall.IsCredit);
            Assert.Equal(380L, headCall.HeadId);
            Assert.Equal(35.000m, headCall.Amount);

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()));
            var statement = await builder.BuildAsync(new DocumentBuildArgs
            {
                Category = "report",
                Type = "supplier-statement",
                EntityId = 24,
                QueryParams = new Dictionary<string, string>()
            });

            Assert.NotNull(statement);
            Assert.Equal("WALLET TRANSFER OUT", statement!.Table.Rows[1][2]);
            Assert.Equal("-", statement.Table.Rows[1][5]);       // DEPOSIT (+)
            Assert.Equal("35.000", statement.Table.Rows[1][6]);  // USAGE (-)
        }

        private static JournalEntryService CreateJournalServiceWithWalletSpy(
            AccountsDbContext db,
            StubSalesPortalClient client,
            SpySalesPortalWalletService walletSpy)
        {
            var localWallet = new LocalWalletService(db, new NoOpWalletNotificationService());
            var walletTransfer = new WalletTransferService(localWallet, walletSpy);
            var finTxService = new FinancialTransactionService(db, client);
            return new JournalEntryService(
                db,
                new NoOpPartyTransferService(),
                walletTransfer,
                finTxService,
                client,
                new PassthroughTransactionalExecutor(),
                new NullIdempotencyStore(),
                new SequentialDocNumberGenerator());
        }

        private sealed class SpySalesPortalWalletService : ISalesPortalWalletService
        {
            public List<(bool IsCredit, long HeadId, decimal Amount, string? IdempotencyKey)> Calls { get; } = new();

            public Task DebitHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken)
                => DebitHeadWalletAsync(headId, amount, reason, null, cancellationToken);

            public Task DebitHeadWalletAsync(long headId, decimal amount, string reason, string? idempotencyKey, CancellationToken cancellationToken)
            {
                Calls.Add((false, headId, amount, idempotencyKey));
                return Task.CompletedTask;
            }

            public Task CreditHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken)
                => CreditHeadWalletAsync(headId, amount, reason, null, cancellationToken);

            public Task CreditHeadWalletAsync(long headId, decimal amount, string reason, string? idempotencyKey, CancellationToken cancellationToken)
            {
                Calls.Add((true, headId, amount, idempotencyKey));
                return Task.CompletedTask;
            }
        }

        [Fact]
        public async Task CreateAsync_BankInsufficientBalance_ThrowsInvalidOperationException()
        {
            using var db = CreateInMemoryDb();

            db.Users.Add(new AccountsUser { Id = 1, Name = "Master", UserType = "master_accountant" });
            var bank = new Bank { Id = 1, BankName = "BBK", AccountNumber = "111", IsActive = true };
            bank.InitializeBalance(10.000m);
            var cash = new Account { Id = 1, Name = "Cash", Type = AccountType.Cash, LedgerType = LedgerType.Asset, IsActive = true };
            cash.InitializeBalance(0m);

            db.Banks.Add(bank);
            db.Accounts.Add(cash);
            await db.SaveChangesAsync();

            var service = CreateJournalService(db);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateAsync(
                    new CreateJournalEntryRequest("bank", 1, "cash", 1, 25.000m, "Too large"),
                    actorUserId: 1,
                    CancellationToken.None));
        }

        [Fact]
        public async Task CreateAsync_NonCashAccountForCashSegment_ThrowsInvalidOperationException()
        {
            using var db = CreateInMemoryDb();

            db.Users.Add(new AccountsUser { Id = 1, Name = "Master", UserType = "master_accountant" });
            var bank = new Bank { Id = 1, BankName = "BBK", AccountNumber = "111", IsActive = true };
            bank.InitializeBalance(100.000m);
            var nonCash = new Account { Id = 2, Name = "Bank Linked Account", Type = AccountType.Bank, LedgerType = LedgerType.Asset, IsActive = true };
            nonCash.InitializeBalance(100.000m);

            db.Banks.Add(bank);
            db.Accounts.Add(nonCash);
            await db.SaveChangesAsync();

            var service = CreateJournalService(db);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateAsync(
                    new CreateJournalEntryRequest("bank", 1, "cash", 2, 10.000m, "Wrong account type"),
                    actorUserId: 1,
                    CancellationToken.None));
        }

        private sealed class NoOpPartyTransferService : IPartyTransferService
        {
            public Task<PartyTransferResult> TransferAsync(PartyReference debitParty, PartyReference creditParty, decimal amount, string description, CancellationToken cancellationToken)
                => throw new NotImplementedException();
        }

        private sealed class NoOpWalletNotificationService : IWalletNotificationService
        {
            public Task PublishWalletChangedAsync(string referenceType, string referenceId, long ownerId, string ownerType, CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            public Task PublishWalletChangedTargetsAsync(string referenceType, string referenceId, IEnumerable<WalletOwnerTarget> targets, CancellationToken cancellationToken = default)
                => Task.CompletedTask;
        }

        private sealed class StubSalesPortalWalletService : ISalesPortalWalletService
        {
            public Task DebitHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task CreditHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        private sealed class PassthroughTransactionalExecutor : ITransactionalExecutor
        {
            public Task<TResult> ExecuteInTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
                => action(cancellationToken);
        }

        private sealed class NullIdempotencyStore : IIdempotencyRecoveryStore
        {
            public Task<IdempotencyRecord?> GetRecordAsync(string id, CancellationToken cancellationToken) => Task.FromResult<IdempotencyRecord?>(null);
            public Task CreatePendingRecordAsync(string id, string scope, string key, string requestHash, string payload, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task CompleteRecordAsync(string id, int statusCode, string body, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task RemovePendingRecordAsync(string id, CancellationToken cancellationToken) => Task.CompletedTask;
        }

        private sealed class SequentialDocNumberGenerator : IDocumentNumberGenerator
        {
            private int _seq = 1;
            public Task<string> GenerateDocumentNumberAsync(string prefix, string sequenceName, CancellationToken ct = default)
                => Task.FromResult($"{prefix}{_seq++:D6}");
        }

        private sealed class StubSalesPortalClient : ISalesPortalClient
        {
            public Task SyncSupplierCostAsync(string referenceType, string referenceId, decimal netCost, decimal salesReturns, CancellationToken cancellationToken) => throw new NotImplementedException();
            public Task SyncGovtFeeUpdateAsync(string serviceType, string externalReference, long paymentId, decimal amount, long? supplierId, string? supplierName, string? referenceNumber, string? description, string? status = "verified", string? salesFeeRowKey = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public Task CreditHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task DebitHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken) => Task.CompletedTask;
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
            public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<HeadDetailResponse?> GetHeadByIdAsync(long id, CancellationToken ct)
                => Task.FromResult<HeadDetailResponse?>(new HeadDetailResponse(
                    Id: id,
                    FirstName: "Head",
                    LastName: $"#{id}",
                    Email: $"head{id}@test.com",
                    MobileNo: "+97300000000",
                    Nationality: "Bahraini",
                    Type: "customer",
                    Status: "active",
                    Wallet: 0m,
                    Address: null,
                    CreatedAt: DateTime.UtcNow));
            public Task<HeadDetailResponse?> UpdateHeadAsync(long id, UpdateHeadRequest request, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<HeadSummaryStatsResponse?> GetHeadsSummaryAsync(long? salesmanId = null, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<bool> DeleteHeadAsync(long id, CancellationToken ct = default) => throw new NotImplementedException();
            public Task<PagedResponse<HeadLedgerEntryResponse>> GetHeadLedgerAsync(long headId, string? type, int page, int pageSize, CancellationToken ct) => throw new NotImplementedException();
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
    }
}
