using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using TexasAccountsPortal.Application.Features.Documents.Builders;
using TexasAccountsPortal.Application.Features.Documents.Models;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Pdf;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class FakeSalesEntriesService : ISalesEntriesService
    {
        public Task<DashboardSummaryResponse> GetDashboardSummaryAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<FlightBookingSummaryResponse>> GetFlightBookingsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SalesEntryDetailResponse<FlightBookingDetailResponse>?> GetFlightBookingByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<HotelBookingSummaryResponse>> GetHotelBookingsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SalesEntryDetailResponse<HotelBookingDetailResponse>?> GetHotelBookingByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SalesEntryDetailResponse<VisaApplicationDetailResponse>?> GetVisaApplicationByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<VfsAppointmentSummaryResponse>> GetVfsAppointmentsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SalesEntryDetailResponse<VfsAppointmentDetailResponse>?> GetVfsAppointmentByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<HolidayPackageSummaryResponse>> GetHolidayPackagesAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SalesEntryDetailResponse<HolidayPackageDetailResponse>?> GetHolidayPackageByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<TransportationSummaryResponse>> GetTransportationsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SalesEntryDetailResponse<TransportationDetailResponse>?> GetTransportationByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<OtherServiceSummaryResponse>> GetOtherServicesAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SalesEntryDetailResponse<OtherServiceDetailResponse>?> GetOtherServiceByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, CancellationToken ct = default) => throw new NotImplementedException();
        public virtual Task<HeadDetailResponse?> GetHeadByIdAsync(long id, string? type = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<HeadDetailResponse?> UpdateHeadAsync(long id, UpdateHeadRequest request, long currentUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<HeadSummaryStatsResponse> GetHeadsSummaryAsync(long? salesmanId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> DeleteHeadAsync(long id, CancellationToken ct = default) => throw new NotImplementedException();
        public virtual Task<PagedResponse<HeadLedgerEntryResponse>> GetHeadLedgerAsync(long headId, string? type = null, int page = 1, int pageSize = 20, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PagedResponse<LeadSummaryResponse>> GetLeadsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<LeadDetailResponse?> GetLeadByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<ReceiptSummaryResponse>> GetReceiptsAsync(int page, int pageSize, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ReceiptDetailResponse?> GetReceiptByIdAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<ReceiptDetailResponse?> GetReceiptByIdentifierAsync(string identifier, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<AccountsReceiptSummaryDto>> GetAccountsReceiptsAsync(int page, int pageSize, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PagedResponse<AccountsReceiptSummaryDto>> GetAccountsReceiptsAsync(int page, int pageSize, string? search, DateTime? startDate, DateTime? endDate, string? status, bool includeAllCategories = false, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ReceiptDetailResponse?> GetAccountsReceiptByIdAsync(long id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IEnumerable<SalesmanResponse>> GetSalesmenAsync(CancellationToken ct) => Task.FromResult<IEnumerable<SalesmanResponse>>(new List<SalesmanResponse>());
        public Task<PagedResponse<OpenDealEntryResponse>> GetOpenDealsAsync(int page, int pageSize, string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<OpenDealsSummaryResponse> GetOpenDealsSummaryAsync(string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IEnumerable<SalesmanReportResponse>> GetSalesmenReportAsync(DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IEnumerable<SalesmanServiceEntryResponse>> GetSalesmanServiceEntriesAsync(long salesmanId, string? salesmanName = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IEnumerable<SalesmanProfitRecordResponse>> GetSalesmanProfitRecordsAsync(long salesmanId, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task UpdatePaymentStatusAsync(string serviceType, long id, string status, long approvedByUserId, long? cashAccountId, string? referenceId, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateBookingProcessingStatusAsync(string serviceType, long id, string status, long userId, bool isMasterAccountant, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateBookingOperationClosedAsync(string serviceType, long id, bool operationClosed, long userId, bool isMasterAccountant, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateReceiptPaymentStatusAsync(long receiptId, string status, long approvedByUserId, long? cashAccountId, string? referenceId, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateReceiptPaymentStatusAsync(long receiptId, string status, long approvedByUserId, long? cashAccountId, long? bankId, string? referenceId, string? reason = null, string? accountantNarration = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateAccountsReceiptStatusAsync(long accountsReceiptId, string status, long reviewedByUserId, long? cashAccountId = null, long? bankId = null, string? referenceId = null, string? reason = null, string? accountantNarration = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ReceiptDetailResponse> CreateReceiptAsync(CreateAccountsReceiptRequest request, long currentUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AccountsReceiptSummaryDto> RetryAccountsReceiptSyncAsync(long id, long currentUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PagedResponse<SalesmanClientSummaryDto>> GetSalesmanClientsAsync(long salesmanId, string clientType, string? search, int page, int pageSize, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<PagedResponse<QuotationSummaryResponse>> GetQuotationsAsync(int page, int pageSize, string? search, string? clientType, long? salesmanId, DateTime? startDate = null, DateTime? endDate = null, string? status = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<QuotationDetailResponse?> GetQuotationByIdAsync(string idOrDoc, CancellationToken ct) => throw new NotImplementedException();
        public Task<byte[]?> GetQuotationPdfAsync(string idOrDoc, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateQuotationStatusAsync(string idOrDoc, string status, string? note = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> AddProfitAdjustmentAsync(SalesmanProfitAdjustmentRequest request, long currentUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IEnumerable<SalesmanProfitAdjustmentHistoryResponse>> GetProfitAdjustmentsAsync(long? salesmanId = null, string? bookingType = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default) => Task.FromResult<IEnumerable<SalesmanProfitAdjustmentHistoryResponse>>(new List<SalesmanProfitAdjustmentHistoryResponse>());
        public Task<TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditReportResponse> GetHeadWalletAuditAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxResponse> RetryHeadWalletOutboxAsync(TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxRequest? request = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletResponse> ReconcileHeadWalletAsync(TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletRequest request, CancellationToken ct = default) => throw new NotImplementedException();
    }

    public class AccountReportDocumentBuilderTests
    {
        private AccountsDbContext CreateInMemoryDb(string dbName)
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: dbName)
                .Options;
            return new AccountsDbContext(options);
        }

        [Fact]
        public async Task BuildAsync_BankStatement_IncludesTypeColumnWithCorrectTypes()
        {
            using var db = CreateInMemoryDb(Guid.NewGuid().ToString());

            var bank = new Bank
            {
                BankName = "Test National Bank",
                AccountNumber = "12345678",
                CreatedBy = 1,
                IsActive = true
            };
            bank.InitializeBalance(1000m);
            db.Banks.Add(bank);

            var cashAcc = new Account
            {
                Name = "Main Drawer",
                Type = AccountType.Cash,
                CreatedBy = 1,
                IsActive = true
            };
            cashAcc.InitializeBalance(500m);
            db.Accounts.Add(cashAcc);
            await db.SaveChangesAsync();

            // 1. Client Receipt deposited to bank
            var txReceipt = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                150m,
                PaymentMethod.Bank,
                createdBy: 1,
                destinationBankId: bank.Id,
                referenceType: TransactionReferenceType.Receipt,
                referenceId: "TXSRCP-001",
                description: "Client payment receipt"
            );
            txReceipt.Approve(1);

            // 2. Cash deposit into bank from cash drawer
            var txDeposit = FinancialTransaction.Create(
                FinancialTransactionType.Contra,
                200m,
                PaymentMethod.Cash,
                createdBy: 1,
                sourceAccountId: cashAcc.Id,
                destinationBankId: bank.Id,
                referenceType: TransactionReferenceType.Transfer,
                description: "Cash deposit to bank"
            );
            txDeposit.Approve(1);

            // 3. Cash withdrawal from bank into cash drawer
            var txWithdrawal = FinancialTransaction.Create(
                FinancialTransactionType.Contra,
                100m,
                PaymentMethod.Bank,
                createdBy: 1,
                sourceBankId: bank.Id,
                destinationAccountId: cashAcc.Id,
                referenceType: TransactionReferenceType.Transfer,
                description: "Cash withdrawal from bank"
            );
            txWithdrawal.Approve(1);

            // 4. Supplier payment from bank
            var txPayment = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                300m,
                PaymentMethod.Bank,
                createdBy: 1,
                sourceBankId: bank.Id,
                referenceType: TransactionReferenceType.SupplierPayment,
                supplierId: 5,
                description: "Payment to airline"
            );
            txPayment.Approve(1);

            // 5. Expense from bank
            var txExpense = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                50m,
                PaymentMethod.Bank,
                createdBy: 1,
                sourceBankId: bank.Id,
                referenceType: TransactionReferenceType.Expense,
                description: "Bank service fee"
            );
            txExpense.Approve(1);

            db.Transactions.AddRange(txReceipt, txDeposit, txWithdrawal, txPayment, txExpense);
            await db.SaveChangesAsync();

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()),
                null
            );

            var args = new DocumentBuildArgs
            {
                Category = "report",
                Type = "bank-statement",
                EntityId = bank.Id,
                QueryParams = new Dictionary<string, string>()
            };

            var model = await builder.BuildAsync(args, CancellationToken.None);

            Assert.NotNull(model);
            Assert.Equal(7, model.Table.Columns.Count);
            Assert.Equal("DESCRIPTION / NARRATIVE", model.Table.Columns[2].Header);
            Assert.Equal("TYPE", model.Table.Columns[3].Header);

            // Row 0 is Opening Balance
            Assert.Equal("OPENING", model.Table.Rows[0][3]);

            // Data rows
            Assert.Equal("RECEIPT", model.Table.Rows[1][3]);
            Assert.Equal("DEPOSIT", model.Table.Rows[2][3]);
            Assert.Equal("WITHDRAWAL", model.Table.Rows[3][3]);
            Assert.Equal("PAYMENT", model.Table.Rows[4][3]);
            Assert.Equal("EXPENSE", model.Table.Rows[5][3]);

            // Total row
            Assert.Equal(7, model.Table.TotalRow.Count);
            Assert.Equal("-", model.Table.TotalRow[3]);
        }

        [Fact]
        public async Task BuildAsync_AccountStatement_IncludesTypeColumnWithCorrectTypes()
        {
            using var db = CreateInMemoryDb(Guid.NewGuid().ToString());

            var bank = new Bank
            {
                BankName = "BBK Bank",
                AccountNumber = "87654321",
                CreatedBy = 1,
                IsActive = true
            };
            bank.InitializeBalance(5000m);
            db.Banks.Add(bank);

            var cashAcc = new Account
            {
                Name = "Branch Drawer",
                Type = AccountType.Cash,
                CreatedBy = 1,
                IsActive = true
            };
            cashAcc.InitializeBalance(300m);
            db.Accounts.Add(cashAcc);
            await db.SaveChangesAsync();

            // 1. Client Receipt in cash
            var txReceipt = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                80m,
                PaymentMethod.Cash,
                createdBy: 1,
                destinationAccountId: cashAcc.Id,
                referenceType: TransactionReferenceType.Receipt,
                referenceId: "TXSRCP-002",
                description: "Cash Receipt"
            );
            txReceipt.Approve(1);

            // 2. Cash deposit from drawer into bank
            var txDeposit = FinancialTransaction.Create(
                FinancialTransactionType.Contra,
                150m,
                PaymentMethod.Cash,
                createdBy: 1,
                sourceAccountId: cashAcc.Id,
                destinationBankId: bank.Id,
                referenceType: TransactionReferenceType.Transfer,
                description: "Cash Banking"
            );
            txDeposit.Approve(1);

            // 3. Cash withdrawal from bank into drawer
            var txWithdrawal = FinancialTransaction.Create(
                FinancialTransactionType.Contra,
                200m,
                PaymentMethod.Bank,
                createdBy: 1,
                sourceBankId: bank.Id,
                destinationAccountId: cashAcc.Id,
                referenceType: TransactionReferenceType.Transfer,
                description: "Drawer Replenishment"
            );
            txWithdrawal.Approve(1);

            // 4. Cash expense
            var txExpense = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                20m,
                PaymentMethod.Cash,
                createdBy: 1,
                sourceAccountId: cashAcc.Id,
                referenceType: TransactionReferenceType.Expense,
                description: "Office tea"
            );
            txExpense.Approve(1);

            db.Transactions.AddRange(txReceipt, txDeposit, txWithdrawal, txExpense);
            await db.SaveChangesAsync();

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()),
                null
            );

            var args = new DocumentBuildArgs
            {
                Category = "report",
                Type = "account-statement",
                EntityId = cashAcc.Id,
                QueryParams = new Dictionary<string, string>()
            };

            var model = await builder.BuildAsync(args, CancellationToken.None);

            Assert.NotNull(model);
            Assert.Equal(7, model.Table.Columns.Count);
            Assert.Equal("DESCRIPTION / NARRATIVE", model.Table.Columns[2].Header);
            Assert.Equal("TYPE", model.Table.Columns[3].Header);

            // Row 0 is Opening Balance
            Assert.Equal("OPENING", model.Table.Rows[0][3]);

            // Data rows
            Assert.Equal("RECEIPT", model.Table.Rows[1][3]);
            Assert.Equal("DEPOSIT", model.Table.Rows[2][3]);
            Assert.Equal("WITHDRAWAL", model.Table.Rows[3][3]);
            Assert.Equal("EXPENSE", model.Table.Rows[4][3]);

            // Total row
            Assert.Equal(7, model.Table.TotalRow.Count);
            Assert.Equal("-", model.Table.TotalRow[3]);
        }

        [Fact]
        public async Task BuildAsync_AccountStatement_ReceiptNarrative_ResolvesHeadName_AndOmitsRedundantClause()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            using var db = new AccountsDbContext(options);

            var cashAcc = new Account
            {
                Name = "Main Cash Drawer",
                Type = AccountType.Cash,
                CreatedBy = 1,
                IsActive = true
            };
            cashAcc.InitializeBalance(0m);
            db.Accounts.Add(cashAcc);
            await db.SaveChangesAsync();

            // Add AccountsReceipt with real head name
            var ar = new AccountsReceipt
            {
                ReceiptNumber = "TXSRCPT000018",
                ReferenceId = "CRCPT-261121-7044",
                DestinationType = "account",
                DestinationAccountId = cashAcc.Id,
                Amount = 100m,
                ClientName = "mahes Kt.",
                ClientType = "customer",
                HeadId = 405,
                Status = "success"
            };
            db.AccountsReceipts.Add(ar);

            // Add incoming receipt transaction with the old redundant text
            var txReceipt = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                100m,
                PaymentMethod.Cash,
                createdBy: 1,
                destinationAccountId: cashAcc.Id,
                referenceType: TransactionReferenceType.Receipt,
                referenceId: "CRCPT-261121-7044",
                description: "Customer receipt [TXSRCPT000018] for Customer Head. Payment Receipt from Client (customer) via Jamal",
                recipientType: RecipientType.Head,
                recipientId: 405
            );
            txReceipt.Approve(1);

            db.Transactions.Add(txReceipt);
            await db.SaveChangesAsync();

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()),
                null
            );

            var args = new DocumentBuildArgs
            {
                Category = "report",
                Type = "account-statement",
                EntityId = cashAcc.Id,
                QueryParams = new Dictionary<string, string>()
            };

            var model = await builder.BuildAsync(args, CancellationToken.None);

            Assert.NotNull(model);
            // Row 0 is Opening, Row 1 is the Receipt
            Assert.Equal("RECEIPT", model.Table.Rows[1][3]);
            Assert.Equal("Customer receipt [TXSRCPT000018] for mahes Kt. (Salesman:Jamal)", model.Table.Rows[1][2]);
        }

        [Fact]
        public async Task BuildAsync_AccountStatement_IncludesSalesmanNameFromAccountsReceipt()
        {
            var options = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;

            using var db = new AccountsDbContext(options);

            var cashAcc = new Account
            {
                Name = "Main Cash Drawer",
                Type = AccountType.Cash,
                CreatedBy = 1,
                IsActive = true
            };
            cashAcc.InitializeBalance(0m);
            db.Accounts.Add(cashAcc);
            await db.SaveChangesAsync();

            var ar = new AccountsReceipt
            {
                ReceiptNumber = "TXSRCPT000017",
                ReferenceId = "CRCPT-261121-7017",
                DestinationType = "account",
                DestinationAccountId = cashAcc.Id,
                Amount = 50m,
                ClientName = "Abdul kader",
                ClientType = "customer",
                HeadId = 401,
                SalesmanName = "Jamal",
                Status = "success"
            };
            db.AccountsReceipts.Add(ar);

            var txReceipt = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                50m,
                PaymentMethod.Cash,
                createdBy: 1,
                destinationAccountId: cashAcc.Id,
                referenceType: TransactionReferenceType.Receipt,
                referenceId: "CRCPT-261121-7017",
                description: "Customer receipt [TXSRCPT000017] for Abdul kader.",
                recipientType: RecipientType.Head,
                recipientId: 401
            );
            txReceipt.Approve(1);

            db.Transactions.Add(txReceipt);
            await db.SaveChangesAsync();

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()),
                null
            );

            var args = new DocumentBuildArgs
            {
                Category = "report",
                Type = "account-statement",
                EntityId = cashAcc.Id,
                QueryParams = new Dictionary<string, string>()
            };

            var model = await builder.BuildAsync(args, CancellationToken.None);

            Assert.NotNull(model);
            Assert.Equal("RECEIPT", model.Table.Rows[1][3]);
            Assert.Equal("Customer receipt [TXSRCPT000017] for Abdul kader. (Salesman:Jamal)", model.Table.Rows[1][2]);
        }

        [Fact]
        public async Task BuildAsync_SupplierStatement_ClassifiesJournalTransfersWithCorrectDirection()
        {
            using var db = CreateInMemoryDb(Guid.NewGuid().ToString());

            var supplier = new Supplier
            {
                Name = "MAFAS TRAVELS",
                Code = "MAFAS",
                IsVerified = true
            };
            supplier.SetInitialWallet(-55m);
            db.Suppliers.Add(supplier);

            var bank = new Bank
            {
                BankName = "KFH Bank",
                AccountNumber = "99990001",
                CreatedBy = 1,
                IsActive = true
            };
            bank.InitializeBalance(500m);
            db.Banks.Add(bank);
            await db.SaveChangesAsync();

            // 1. Supplier -> Head (Supplier debited via WalletDebit + Transfer -> WALLET TRANSFER OUT, -123.210)
            var txSupplierToHead = FinancialTransaction.Create(
                FinancialTransactionType.WalletDebit,
                123.210m,
                PaymentMethod.Wallet,
                createdBy: 1,
                referenceType: TransactionReferenceType.Transfer,
                referenceId: "TXSJRN000017",
                description: "Journal Entry Debit to HAKEEM WE GUIDE",
                supplierId: supplier.Id,
                supplierName: supplier.Name,
                recipientType: RecipientType.Supplier,
                recipientId: supplier.Id,
                initialStatus: FinancialTransactionStatus.Approved
            );

            // 2. Head -> Supplier (Supplier credited via Incoming + Wallet + Transfer -> WALLET TRANSFER IN, +50.000)
            var txHeadToSupplier = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                50.000m,
                PaymentMethod.Wallet,
                createdBy: 1,
                referenceType: TransactionReferenceType.Transfer,
                referenceId: "TXSJRN000018",
                description: "Journal Entry Credit from CUSTOMER X",
                supplierId: supplier.Id,
                supplierName: supplier.Name,
                recipientType: RecipientType.Supplier,
                recipientId: supplier.Id,
                initialStatus: FinancialTransactionStatus.Approved
            );

            // 3. Bank -> Supplier (Treasury outgoing transfer crediting supplier -> WALLET TRANSFER IN, +40.000)
            var txBankToSupplier = FinancialTransaction.Create(
                FinancialTransactionType.Outgoing,
                40.000m,
                PaymentMethod.Bank,
                createdBy: 1,
                sourceBankId: bank.Id,
                referenceType: TransactionReferenceType.Transfer,
                referenceId: "TXSJRN000019",
                description: "Journal Entry Transfer from KFH Bank to MAFAS TRAVELS",
                supplierId: supplier.Id,
                supplierName: supplier.Name,
                recipientType: RecipientType.Supplier,
                recipientId: supplier.Id,
                initialStatus: FinancialTransactionStatus.Approved
            );

            // 4. Supplier -> Bank (Treasury incoming transfer debiting supplier -> WALLET TRANSFER OUT, -21.790)
            var txSupplierToBank = FinancialTransaction.Create(
                FinancialTransactionType.Incoming,
                21.790m,
                PaymentMethod.Bank,
                createdBy: 1,
                destinationBankId: bank.Id,
                referenceType: TransactionReferenceType.Transfer,
                referenceId: "TXSJRN000020",
                description: "Journal Entry Transfer from MAFAS TRAVELS to KFH Bank",
                supplierId: supplier.Id,
                supplierName: supplier.Name,
                recipientType: RecipientType.Supplier,
                recipientId: supplier.Id,
                initialStatus: FinancialTransactionStatus.Approved
            );

            db.Transactions.AddRange(txSupplierToHead, txHeadToSupplier, txBankToSupplier, txSupplierToBank);
            await db.SaveChangesAsync();

            var builder = new AccountReportDocumentBuilder(
                db,
                new FakeSalesEntriesService(),
                Options.Create(new DocumentOptions()),
                null
            );

            var args = new DocumentBuildArgs
            {
                Category = "report",
                Type = "supplier-statement",
                EntityId = supplier.Id,
                QueryParams = new Dictionary<string, string>()
            };

            var model = await builder.BuildAsync(args, CancellationToken.None);

            Assert.NotNull(model);
            // Row 0 = OPENING BALANCE, Rows 1..4 = the 4 transfers
            Assert.Equal("WALLET TRANSFER OUT", model.Table.Rows[1][2]);
            Assert.Equal("-", model.Table.Rows[1][5]);
            Assert.Equal("123.210", model.Table.Rows[1][6]);
            Assert.Equal("-123.210", model.Table.Rows[1][7]);

            Assert.Equal("WALLET TRANSFER IN", model.Table.Rows[2][2]);
            Assert.Equal("50.000", model.Table.Rows[2][5]);
            Assert.Equal("-", model.Table.Rows[2][6]);
            Assert.Equal("-73.210", model.Table.Rows[2][7]);

            Assert.Equal("WALLET TRANSFER IN", model.Table.Rows[3][2]);
            Assert.Equal("40.000", model.Table.Rows[3][5]);
            Assert.Equal("-", model.Table.Rows[3][6]);
            Assert.Equal("-33.210", model.Table.Rows[3][7]);

            Assert.Equal("WALLET TRANSFER OUT", model.Table.Rows[4][2]);
            Assert.Equal("-", model.Table.Rows[4][5]);
            Assert.Equal("21.790", model.Table.Rows[4][6]);
            Assert.Equal("-55.000", model.Table.Rows[4][7]);
        }

        private sealed class SalesLedgerStubService : FakeSalesEntriesService
        {
            private readonly HeadDetailResponse _head;
            private readonly List<HeadLedgerEntryResponse> _entries;

            public SalesLedgerStubService(HeadDetailResponse head, List<HeadLedgerEntryResponse> entries)
            {
                _head = head;
                _entries = entries;
            }

            public override Task<HeadDetailResponse?> GetHeadByIdAsync(long id, string? type = null, CancellationToken ct = default)
                => Task.FromResult<HeadDetailResponse?>(_head);

            public override Task<PagedResponse<HeadLedgerEntryResponse>> GetHeadLedgerAsync(long headId, string? type = null, int page = 1, int pageSize = 20, CancellationToken ct = default)
                => Task.FromResult(PagedResponse<HeadLedgerEntryResponse>.Create(_entries, _entries.Count, page, pageSize));
        }

        [Fact]
        public async Task BuildAsync_SalesLedger_IncludesProcessStatusDealStatusAndSupplierCost_WithoutExtraKpiCards()
        {
            using var db = CreateInMemoryDb(Guid.NewGuid().ToString());
            var head = new HeadDetailResponse(
                42,
                "Test",
                "Customer",
                "test@texas.com",
                "12345678",
                "Bahraini",
                "customer",
                "active",
                -15.000m,
                null,
                new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
                "ASHKAR K");

            var entries = new List<HeadLedgerEntryResponse>
            {
                new(101, "deposit", "Receipt TXSRCPT001", 0m, 50.000m, 50.000m, new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc), "Cash"),
                new(102, "visa", "Visa TXSVISA001", 40.000m, 0m, 10.000m, new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc), "Wallet", 102, "printed", false, "TXSVISA001", 12.500m),
                new(103, "flight", "Flight TXSFLT002", 25.000m, 0m, -15.000m, new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), "Wallet", 103, "success", true, "TXSFLT002", 18.000m)
            };

            var builder = new AccountReportDocumentBuilder(
                db,
                new SalesLedgerStubService(head, entries),
                Options.Create(new DocumentOptions()),
                null);

            var model = await builder.BuildAsync(new DocumentBuildArgs
            {
                Category = "report",
                Type = "sales-ledger",
                EntityId = 42,
                QueryParams = new Dictionary<string, string>()
            }, CancellationToken.None);

            Assert.NotNull(model);
            Assert.True(model.IsLandscape);

            // 9 columns: existing 6 + Process Status, Deal Status, Supplier Cost only (no Payment Method)
            Assert.Equal(
                new[] { "DATE", "TYPE", "REFERENCE NARRATION", "PROCESS STATUS", "DEAL STATUS", "SUPPLIER COST", "DEBIT (-)", "CREDIT (+)", "RUNNING BAL" },
                model.Table.Columns.ConvertAll(c => c.Header));

            // Existing 4 financial summary cards only (no extra operational KPI cards)
            Assert.Equal(4, model.SummaryCards.Count);
            Assert.Equal(
                new[] { "Opening Balance", "Total Deposited / Paid (+)", "Total Invoiced / Charges (-)", "Wallet Balance" },
                model.SummaryCards.ConvertAll(c => c.Label));

            // Row 0 = Opening Balance, Rows 1..3 = ledger entries
            Assert.Equal(4, model.Table.Rows.Count);
            Assert.Equal("Printed", model.Table.Rows[2][3]);
            Assert.Equal("Open Deal", model.Table.Rows[2][4]);
            Assert.Equal("12.500", model.Table.Rows[2][5]);
            Assert.Equal("+10.000", model.Table.Rows[2][8]);

            Assert.Equal("Success", model.Table.Rows[3][3]);
            Assert.Equal("Closed Deal", model.Table.Rows[3][4]);
            Assert.Equal("18.000", model.Table.Rows[3][5]);
            Assert.Equal("-15.000", model.Table.Rows[3][8]);

            Assert.NotNull(model.Table.TotalRow);
            Assert.Equal("30.500", model.Table.TotalRow![5]);
            Assert.Equal("65.000", model.Table.TotalRow![6]);
            Assert.Equal("50.000", model.Table.TotalRow![7]);
            Assert.Equal("-15.000", model.Table.TotalRow![8]);
        }

        [Fact]
        public async Task BuildAsync_SalesLedger_AppliesRowFiltersPreservingRunningBalance_AndRendersPdf()
        {
            QuestPDF.Settings.License = LicenseType.Community;
            using var db = CreateInMemoryDb(Guid.NewGuid().ToString());
            var head = new HeadDetailResponse(
                42,
                "Test",
                "Customer",
                "test@texas.com",
                "12345678",
                "Bahraini",
                "customer",
                "active",
                -15.000m,
                null,
                new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc));

            var entries = new List<HeadLedgerEntryResponse>
            {
                new(101, "deposit", "Receipt TXSRCPT001", 0m, 50.000m, 50.000m, new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc), "Cash"),
                new(102, "visa", "Visa TXSVISA001", 40.000m, 0m, 10.000m, new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc), "Wallet", 102, "printed", false, "TXSVISA001", 12.500m),
                new(103, "flight", "Flight TXSFLT002", 25.000m, 0m, -15.000m, new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), "Wallet", 103, "success", true, "TXSFLT002", 18.000m)
            };

            var builder = new AccountReportDocumentBuilder(
                db,
                new SalesLedgerStubService(head, entries),
                Options.Create(new DocumentOptions { LogoPath = "" }),
                null);

            var model = await builder.BuildAsync(new DocumentBuildArgs
            {
                Category = "report",
                Type = "sales-ledger",
                EntityId = 42,
                QueryParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["dealStatus"] = "open",
                    ["processingStatus"] = "printed"
                }
            }, CancellationToken.None);

            Assert.NotNull(model);
            // Opening row + 1 matching row (Visa TXSVISA001)
            Assert.Equal(2, model.Table.Rows.Count);
            Assert.Equal("Visa TXSVISA001", model.Table.Rows[1][2]);
            Assert.Equal("+10.000", model.Table.Rows[1][8]);
            Assert.Equal("12.500", model.Table.TotalRow![5]);
            Assert.Equal("40.000", model.Table.TotalRow![6]);

            var doc = new GenericDocumentPdfDocument(model, System.IO.Path.GetTempPath());
            var pdfBytes = doc.GeneratePdf();
            Assert.True(pdfBytes.Length > 500);
        }
    }
}
