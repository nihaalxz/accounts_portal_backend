using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Contracts.SupplierPayments;
using TexasAccountsPortal.Contracts.SalesReturns;
using TexasAccountsPortal.Contracts.PurchaseReturns;
using TexasAccountsPortal.Contracts.Transactions;
using TexasAccountsPortal.Contracts.Notifications;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;
using TexasAccountsPortal.Infrastructure.Data;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public class SalesEntriesService : ISalesEntriesService
    {
        private readonly IDbContextFactory<AccountsDbContext> _dbContextFactory;
        private readonly ISalesPortalClient _salesPortalClient;
        private readonly IFinancialPostingService _postingService;
        private readonly IReceiptNotificationService _receiptNotificationService;
        private readonly IServicePaymentApprovalWorkflow _approvalWorkflow;
        private readonly Microsoft.Extensions.Configuration.IConfiguration? _configuration;

        public SalesEntriesService(
            IDbContextFactory<AccountsDbContext> dbContextFactory,
            ISalesPortalClient salesPortalClient,
            IFinancialPostingService postingService,
            IReceiptNotificationService receiptNotificationService,
            IServicePaymentApprovalWorkflow approvalWorkflow,
            Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
        {
            _dbContextFactory = dbContextFactory;
            _salesPortalClient = salesPortalClient;
            _postingService = postingService;
            _receiptNotificationService = receiptNotificationService;
            _approvalWorkflow = approvalWorkflow;
            _configuration = configuration;
        }

        public async Task<DashboardSummaryResponse> GetDashboardSummaryAsync(CancellationToken ct)
        {
            return await _salesPortalClient.GetDashboardSummaryAsync(ct);
        }

        public async Task<PagedResponse<FlightBookingSummaryResponse>> GetFlightBookingsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetFlightBookingsAsync(page, pageSize, status, search, startDate, endDate, ct);
        }

        public async Task<SalesEntryDetailResponse<FlightBookingDetailResponse>?> GetFlightBookingByIdAsync(long id, CancellationToken ct)
        {
            return await AggregateBookingDetailAsync(id, "flight_booking", TransactionReferenceType.Sale, _salesPortalClient.GetFlightBookingByIdAsync(id, ct), ct);
        }

        public async Task<PagedResponse<HotelBookingSummaryResponse>> GetHotelBookingsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetHotelBookingsAsync(page, pageSize, status, search, startDate, endDate, ct);
        }

        public async Task<SalesEntryDetailResponse<HotelBookingDetailResponse>?> GetHotelBookingByIdAsync(long id, CancellationToken ct)
        {
            return await AggregateBookingDetailAsync(id, "hotel_booking", TransactionReferenceType.Sale, _salesPortalClient.GetHotelBookingByIdAsync(id, ct), ct);
        }

        public async Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            var result = await _salesPortalClient.GetVisaApplicationsAsync(page, pageSize, status, search, startDate, endDate, ct);
            if (result?.Items == null || result.Items.Count == 0)
            {
                return result!;
            }

            var candidateRefsById = new Dictionary<long, HashSet<string>>();
            var allCandidateRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in result.Items)
            {
                var norm = (item.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace('_', ' ');
                if (!item.OperationClosed && (norm == "under review" || norm == "processing"))
                {
                    var refs = TransactionReferenceTypeParser.BuildBookingCandidateRefs("visa", item.Id.ToString());
                    if (!string.IsNullOrWhiteSpace(item.DocumentNumber))
                    {
                        refs.Add(item.DocumentNumber.Trim());
                    }
                    candidateRefsById[item.Id] = refs;
                    foreach (var r in refs)
                    {
                        allCandidateRefs.Add(r);
                    }
                }
            }

            var matchedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (allCandidateRefs.Count > 0)
            {
                var visaAliases = GetServiceTypeAliases("visa_application");
                var refList = allCandidateRefs.ToList();

                using var localDb = _dbContextFactory.CreateDbContext();
                var approvedRefs = await localDb.SupplierPayments
                    .AsNoTracking()
                    .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                                p.ExternalReference != null &&
                                refList.Contains(p.ExternalReference) &&
                                (p.ServiceType == null || visaAliases.Contains(p.ServiceType)))
                    .Select(p => p.ExternalReference!)
                    .Distinct()
                    .ToListAsync(ct);

                foreach (var r in approvedRefs)
                {
                    matchedRefs.Add(r);
                }
            }

            var enrichedItems = result.Items.Select(item =>
            {
                var norm = (item.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace('_', ' ');
                bool isRejectPending = norm == "reject pending";
                bool hasApprovedPayment = candidateRefsById.TryGetValue(item.Id, out var itemRefs) &&
                                          itemRefs.Any(r => matchedRefs.Contains(r));
                bool canCompleteOperatorWork = !item.OperationClosed &&
                                               hasApprovedPayment &&
                                               (norm == "under review" || norm == "processing");

                return item with
                {
                    HasApprovedSupplierPayment = hasApprovedPayment,
                    HasOperationsAlert = isRejectPending || canCompleteOperatorWork
                };
            }).ToList();

            return result with { Items = enrichedItems };
        }

        public async Task<SalesEntryDetailResponse<VisaApplicationDetailResponse>?> GetVisaApplicationByIdAsync(long id, CancellationToken ct)
        {
            return await AggregateBookingDetailAsync(id, "visa_application", TransactionReferenceType.Sale, _salesPortalClient.GetVisaApplicationByIdAsync(id, ct), ct);
        }

        public async Task<PagedResponse<VfsAppointmentSummaryResponse>> GetVfsAppointmentsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetVfsAppointmentsAsync(page, pageSize, status, search, startDate, endDate, ct);
        }

        public async Task<SalesEntryDetailResponse<VfsAppointmentDetailResponse>?> GetVfsAppointmentByIdAsync(long id, CancellationToken ct)
        {
            return await AggregateBookingDetailAsync(id, "vfs_appointment", TransactionReferenceType.Sale, _salesPortalClient.GetVfsAppointmentByIdAsync(id, ct), ct);
        }

        public async Task<PagedResponse<HolidayPackageSummaryResponse>> GetHolidayPackagesAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetHolidayPackagesAsync(page, pageSize, status, search, startDate, endDate, ct);
        }

        public async Task<SalesEntryDetailResponse<HolidayPackageDetailResponse>?> GetHolidayPackageByIdAsync(long id, CancellationToken ct)
        {
            return await AggregateBookingDetailAsync(id, "holiday_package", TransactionReferenceType.Sale, _salesPortalClient.GetHolidayPackageByIdAsync(id, ct), ct);
        }

        public async Task<PagedResponse<TransportationSummaryResponse>> GetTransportationsAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetTransportationsAsync(page, pageSize, status, search, startDate, endDate, ct);
        }

        public async Task<SalesEntryDetailResponse<TransportationDetailResponse>?> GetTransportationByIdAsync(long id, CancellationToken ct)
        {
            return await AggregateBookingDetailAsync(id, "transportation", TransactionReferenceType.Sale, _salesPortalClient.GetTransportationByIdAsync(id, ct), ct);
        }

        public async Task<PagedResponse<OtherServiceSummaryResponse>> GetOtherServicesAsync(int page, int pageSize, string? status, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetOtherServicesAsync(page, pageSize, status, search, startDate, endDate, ct);
        }

        public async Task<SalesEntryDetailResponse<OtherServiceDetailResponse>?> GetOtherServiceByIdAsync(long id, CancellationToken ct)
        {
            return await AggregateBookingDetailAsync(id, "other_service", TransactionReferenceType.Sale, _salesPortalClient.GetOtherServiceByIdAsync(id, ct), ct);
        }

        public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type = null, CancellationToken ct = default)
        {
            return GetHeadsAsync(page, pageSize, search, type, null, null, null, ct);
        }

        public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, CancellationToken ct = default)
        {
            return GetHeadsAsync(page, pageSize, search, type, salesmanId, null, null, ct);
        }

        public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, string? sortBy, string? sortOrder, CancellationToken ct = default)
        {
            return GetHeadsAsync(page, pageSize, search, type, salesmanId, sortBy, sortOrder, null, ct);
        }

        public Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, string? sortBy, string? sortOrder, string? balanceFilter, CancellationToken ct = default)
        {
            return GetHeadsAsync(page, pageSize, search, type, salesmanId, sortBy, sortOrder, balanceFilter, null, null, ct);
        }

        public async Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, string? sortBy, string? sortOrder, string? balanceFilter, DateTime? startDate, DateTime? endDate, CancellationToken ct = default)
        {
            var filterType = (type ?? "").Trim();
            if (string.Equals(filterType, "all", StringComparison.OrdinalIgnoreCase))
            {
                filterType = null;
            }

            try
            {
                var salesPortalHeads = await _salesPortalClient.GetHeadsAsync(page, pageSize, search, filterType, salesmanId, sortBy, sortOrder, balanceFilter, startDate, endDate, ct);
                if (salesPortalHeads != null)
                {
                    return salesPortalHeads;
                }
            }
            catch
            {
                // Fallback if sales portal down
            }

            return PagedResponse<HeadSummaryResponse>.Create(new List<HeadSummaryResponse>(), 0, page, pageSize);
        }

        public Task<HeadSummaryStatsResponse> GetHeadsSummaryAsync(long? salesmanId, CancellationToken ct = default)
        {
            return GetHeadsSummaryAsync(salesmanId, null, null, ct);
        }

        public async Task<HeadSummaryStatsResponse> GetHeadsSummaryAsync(long? salesmanId, DateTime? startDate, DateTime? endDate, CancellationToken ct = default)
        {
            try
            {
                var stats = await _salesPortalClient.GetHeadsSummaryAsync(salesmanId, startDate, endDate, ct);
                if (stats != null && (stats.TotalCount > 0 || stats.TotalWallet != 0 || stats.TotalFinalizedProfit != 0 || startDate.HasValue || endDate.HasValue))
                {
                    return stats;
                }
            }
            catch
            {
            }

            try
            {
                var allHeads = await _salesPortalClient.GetHeadsAsync(1, 5000, null, null, salesmanId, null, null, null, startDate, endDate, ct);
                if (allHeads?.Items != null && allHeads.Items.Count > 0)
                {
                    var items = allHeads.Items;
                    var total = allHeads.TotalCount > 0 ? allHeads.TotalCount : items.Count;
                    var customers = items.Count(h => string.IsNullOrWhiteSpace(h.Type) || h.Type.Equals("customer", StringComparison.OrdinalIgnoreCase) || h.Type.Equals("head", StringComparison.OrdinalIgnoreCase));
                    var agents = items.Count(h => !string.IsNullOrWhiteSpace(h.Type) && h.Type.Equals("agent", StringComparison.OrdinalIgnoreCase));
                    var walletSum = items.Sum(h => h.Wallet);
                    var positiveWalletSum = items.Where(h => h.Wallet > 0).Sum(h => h.Wallet);
                    var negativeWalletSum = items.Where(h => h.Wallet < 0).Sum(h => h.Wallet);
                    return new HeadSummaryStatsResponse(total, customers, agents, walletSum, positiveWalletSum, negativeWalletSum);
                }
            }
            catch
            {
            }

            return new HeadSummaryStatsResponse(0, 0, 0, 0m);
        }

        public async Task<bool> DeleteHeadAsync(long id, CancellationToken ct = default)
        {
            var salesSuccess = await _salesPortalClient.DeleteHeadAsync(id, ct);
            if (!salesSuccess)
            {
                return false;
            }

            using var dbContext = await _dbContextFactory.CreateDbContextAsync(ct);

            var receipts = await dbContext.AccountsReceipts
                .Where(r => r.HeadId == id || r.AgentId == id)
                .ToListAsync(ct);
            if (receipts.Count > 0)
            {
                dbContext.AccountsReceipts.RemoveRange(receipts);
            }

            var journals = await dbContext.Journals
                .Where(j => (j.DebitPartyId == id && (j.DebitPartyType == "Head" || j.DebitPartyType == "Customer" || j.DebitPartyType == "Agent")) ||
                            (j.CreditPartyId == id && (j.CreditPartyType == "Head" || j.CreditPartyType == "Customer" || j.CreditPartyType == "Agent")))
                .ToListAsync(ct);
            if (journals.Count > 0)
            {
                dbContext.Journals.RemoveRange(journals);
            }

            var agent = await dbContext.Agents.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (agent != null)
            {
                dbContext.Agents.Remove(agent);
            }

            await dbContext.SaveChangesAsync(ct);
            return true;
        }

        public async Task<HeadDetailResponse?> GetHeadByIdAsync(long id, string? type = null, CancellationToken ct = default)
        {
            using var dbContext = await _dbContextFactory.CreateDbContextAsync(ct);

            var isAgent = string.Equals(type, "agent", StringComparison.OrdinalIgnoreCase);

            if (isAgent)
            {
                var agent = await dbContext.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
                if (agent != null)
                {
                    string? salesmanName = null;
                    if (agent.SalesmanId.HasValue)
                    {
                        var salesmen = await GetSalesmenAsync(ct);
                        salesmanName = salesmen.FirstOrDefault(s => s.Id == agent.SalesmanId.Value)?.Name;
                    }

                    return new HeadDetailResponse(
                        agent.Id,
                        agent.FirstName,
                        agent.LastName,
                        agent.EmailId ?? string.Empty,
                        agent.PhoneNo ?? string.Empty,
                        agent.Nationality ?? "Bahraini",
                        "agent",
                        "active",
                        agent.Wallet,
                        agent.Address,
                        agent.CreatedAt,
                        salesmanName
                    );
                }
            }

            try
            {
                var head = await _salesPortalClient.GetHeadByIdAsync(id, ct);
                if (head != null) return head;
            }
            catch
            {
                // Fallback to local DB
            }

            if (!isAgent)
            {
                var fallbackAgent = await dbContext.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
                if (fallbackAgent != null)
                {
                    string? salesmanName = null;
                    if (fallbackAgent.SalesmanId.HasValue)
                    {
                        var salesmen = await GetSalesmenAsync(ct);
                        salesmanName = salesmen.FirstOrDefault(s => s.Id == fallbackAgent.SalesmanId.Value)?.Name;
                    }

                    return new HeadDetailResponse(
                        fallbackAgent.Id,
                        fallbackAgent.FirstName,
                        fallbackAgent.LastName,
                        fallbackAgent.EmailId ?? string.Empty,
                        fallbackAgent.PhoneNo ?? string.Empty,
                        fallbackAgent.Nationality ?? "Bahraini",
                        "agent",
                        "active",
                        fallbackAgent.Wallet,
                        fallbackAgent.Address,
                        fallbackAgent.CreatedAt,
                        salesmanName
                    );
                }
            }

            return null;
        }

        public async Task<HeadDetailResponse?> UpdateHeadAsync(long id, UpdateHeadRequest request, long currentUserId, CancellationToken ct = default)
        {
            // 1. Update on Sales Portal
            var updated = await _salesPortalClient.UpdateHeadAsync(id, request, ct);
            if (updated == null)
            {
                return null;
            }

            // 2. Synchronize local Agent record if exists in Accounts Portal
            try
            {
                using var db = await _dbContextFactory.CreateDbContextAsync(ct);
                var localAgent = await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct);
                if (localAgent != null)
                {
                    localAgent.FirstName = request.FirstName.Trim();
                    localAgent.LastName = request.LastName?.Trim() ?? string.Empty;
                    localAgent.EmailId = request.Email.Trim();
                    localAgent.PhoneNo = request.MobileNo.Trim();
                    localAgent.Nationality = request.Nationality?.Trim() ?? "Bahraini";
                    localAgent.Address = request.Address?.Trim() ?? string.Empty;
                    await db.SaveChangesAsync(ct);
                }
            }
            catch
            {
                // Ignore local synchronization errors if agent table not present
            }

            return updated;
        }

        public async Task<PagedResponse<HeadLedgerEntryResponse>> GetHeadLedgerAsync(long headId, string? type = null, int page = 1, int pageSize = 20, CancellationToken ct = default)
        {
            var combinedEntries = new List<HeadLedgerEntryResponse>();
            var isAgent = string.Equals(type, "agent", StringComparison.OrdinalIgnoreCase);

            using var dbContext = await _dbContextFactory.CreateDbContextAsync(ct);

            // 1. Fetch approved journals for this head/agent ID matching party type
            var targetPartyType = isAgent ? "agent" : "head";
            var journals = await dbContext.Journals
                .AsNoTracking()
                .Where(j => j.Status == FinancialTransactionStatus.Approved &&
                    ((j.DebitPartyId == headId && (j.DebitPartyType == targetPartyType || (!isAgent && j.DebitPartyType == "customer"))) ||
                     (j.CreditPartyId == headId && (j.CreditPartyType == targetPartyType || (!isAgent && j.CreditPartyType == "customer")))))
                .ToListAsync(ct);

            var journalNumbers = new HashSet<string>(journals.Select(j => j.JournalNumber), StringComparer.OrdinalIgnoreCase);

            foreach (var j in journals)
            {
                bool matchesDebitSide = j.DebitPartyId == headId &&
                    (j.DebitPartyType == targetPartyType || (!isAgent && j.DebitPartyType == "customer"));
                bool matchesCreditSide = j.CreditPartyId == headId &&
                    (j.CreditPartyType == targetPartyType || (!isAgent && j.CreditPartyType == "customer"));

                decimal debit = 0;
                decimal credit = 0;
                var entryMode = j.GetEntryMode();
                if (entryMode == Journal.EntryModeDirectSettlement)
                {
                    if (matchesDebitSide || matchesCreditSide) credit = j.Amount;
                }
                else if (entryMode == Journal.EntryModeDirectReversal)
                {
                    if (matchesDebitSide || matchesCreditSide) debit = j.Amount;
                }
                else
                {
                    if (matchesDebitSide) debit = j.Amount;
                    if (matchesCreditSide) credit = j.Amount;
                }

                if (debit > 0 || credit > 0)
                {
                    string narrative = string.IsNullOrWhiteSpace(j.Note)
                        ? $"Journal Transfer: {j.JournalNumber}"
                        : $"Journal Transfer: {j.JournalNumber} - {j.Note}";

                    combinedEntries.Add(new HeadLedgerEntryResponse(
                        j.Id,
                        "journal_transfer",
                        narrative,
                        debit,
                        credit,
                        credit - debit,
                        j.ApprovedAt ?? j.CreatedAt,
                        "Journal Transfer"
                    ));
                }
            }

            // 2. Fetch approved transactions for this headId/recipientId matching recipient type
            var targetRecipientType = isAgent ? RecipientType.Agent : RecipientType.Head;
            var txns = await dbContext.Transactions
                .AsNoTracking()
                .Where(t => t.Status == FinancialTransactionStatus.Approved &&
                            t.RecipientId == headId &&
                            (t.RecipientType == targetRecipientType || (!isAgent && t.RecipientType == null)))
                .ToListAsync(ct);

            var addedTransactionIds = new HashSet<long>();

            // Fetch local accounts receipts for this client
            var localReceipts = await dbContext.AccountsReceipts
                .AsNoTracking()
                .Where(r => (isAgent ? r.AgentId == headId : r.HeadId == headId))
                .ToListAsync(ct);

            var syncedReceiptDocNos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ar in localReceipts)
            {
                if (!string.IsNullOrWhiteSpace(ar.SalesPortalDocumentNumber))
                    syncedReceiptDocNos.Add(ar.SalesPortalDocumentNumber.Trim());
                if (!string.IsNullOrWhiteSpace(ar.SalesPortalReceiptId))
                    syncedReceiptDocNos.Add(ar.SalesPortalReceiptId.Trim());
            }

            foreach (var t in txns)
            {
                // Skip financial transactions generated by Journal Transfers, Sales Returns, or Receipts to prevent duplicate ledger postings
                if (!string.IsNullOrEmpty(t.ReferenceId) && (
                    journalNumbers.Contains(t.ReferenceId) ||
                    t.ReferenceId.StartsWith("TXSRCPT", StringComparison.OrdinalIgnoreCase) ||
                    syncedReceiptDocNos.Contains(t.ReferenceId)
                ))
                    continue;

                // Skip all receipts (receipts are represented by Sales Portal ledger deposits/receipts or local AccountsReceipts)
                if (t.ReferenceType == TransactionReferenceType.Receipt ||
                    t.ReceiptOrigin == ReceiptOrigin.ClientWallet ||
                    string.Equals(t.ReferenceType?.ToString(), "receipt", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t.ReferenceType?.ToString(), "accounts_receipt", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Skip sales returns (already handled in step 2b)
                if (t.TransactionType == FinancialTransactionType.SalesReturn ||
                    t.ReferenceType == TransactionReferenceType.Refund ||
                    string.Equals(t.ReferenceType?.ToString(), "salesreturn", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Skip credit sale charges / wallet debits for bookings / sales (all bookings are already fetched directly from Sales Portal with full operational metadata in step 3)
                if (t.TransactionType == FinancialTransactionType.WalletDebit ||
                    t.ReferenceType == TransactionReferenceType.Sale ||
                    t.ReferenceType == TransactionReferenceType.Flight ||
                    t.ReferenceType == TransactionReferenceType.Hotel ||
                    t.ReferenceType == TransactionReferenceType.Visa ||
                    t.ReferenceType == TransactionReferenceType.Holiday ||
                    t.ReferenceType == TransactionReferenceType.Transport ||
                    t.ReferenceType == TransactionReferenceType.Vfs ||
                    t.ReferenceType == TransactionReferenceType.Other ||
                    (t.Description != null && (
                        t.Description.StartsWith("Credit Sale charge", StringComparison.OrdinalIgnoreCase) ||
                        t.Description.Contains("Booking #TXS", StringComparison.OrdinalIgnoreCase) ||
                        t.Description.Contains("Wallet Debit", StringComparison.OrdinalIgnoreCase)
                    )))
                    continue;

                if (t.Description != null && (
                    t.Description.StartsWith("Journal Entry", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.StartsWith("Journal Transfer", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.StartsWith("Sales Return", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.StartsWith("Payment approved", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.Contains("payment approved for Receipt", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.Contains("Cash payment approved for Receipt", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.Contains("Receipt TXS", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.Contains("Customer receipt", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.Contains("Agent receipt", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.Contains("TXSRCPT", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.StartsWith("BEING CASH RCVD", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.StartsWith("BEING PAYMENT RCVD", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.StartsWith("BEING CASH RECEIVED", StringComparison.OrdinalIgnoreCase) ||
                    t.Description.StartsWith("BEING PAYMENT RECEIVED", StringComparison.OrdinalIgnoreCase) ||
                    journalNumbers.Any(jn => t.Description.Contains(jn, StringComparison.OrdinalIgnoreCase)) ||
                    syncedReceiptDocNos.Any(sd => t.Description.Contains(sd, StringComparison.OrdinalIgnoreCase))
                ))
                    continue;

                if (t.ReferenceType.HasValue && t.ReferenceType.Value == TransactionReferenceType.Transfer)
                {
                    if (journalNumbers.Any(jn => (t.Description != null && t.Description.Contains(jn, StringComparison.OrdinalIgnoreCase)) || (t.ReferenceId != null && t.ReferenceId.Contains(jn, StringComparison.OrdinalIgnoreCase))))
                        continue;
                }

                if (addedTransactionIds.Add(t.Id))
                {
                    decimal debit = 0;
                    decimal credit = 0;
                    if (t.TransactionType == FinancialTransactionType.Incoming)
                    {
                        credit = t.Amount;
                    }
                    else
                    {
                        debit = t.Amount;
                    }

                    combinedEntries.Add(new HeadLedgerEntryResponse(
                        t.Id,
                        t.TransactionType.ToString().ToLowerInvariant(),
                        t.Description ?? t.ReferenceType?.ToString() ?? "Accounts Transaction",
                        debit,
                        credit,
                        credit - debit,
                        t.CreatedAt,
                        t.TransactionType == FinancialTransactionType.Incoming ? "Incoming" : "Outgoing"
                    ));
                }
            }

            // 2b. Fetch approved Sales Returns for this headId/recipientId matching recipient type
            var salesReturns = await dbContext.SalesReturns
                .AsNoTracking()
                .Where(s => s.RecipientId == headId && (s.RecipientType == targetRecipientType || (!isAgent && s.RecipientType == RecipientType.Head)) && s.Status == FinancialTransactionStatus.Approved)
                .ToListAsync(ct);

            foreach (var sr in salesReturns)
            {
                if (!combinedEntries.Any(e => e.Id == sr.Id && (string.Equals(e.Type, "sales_return", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Type, "salesreturn", StringComparison.OrdinalIgnoreCase))))
                {
                    decimal credit = sr.Amount;
                    decimal debit = 0;
                    string narrative = string.IsNullOrWhiteSpace(sr.Reason)
                        ? $"Sales Return: {sr.DocumentNumber}"
                        : $"Sales Return: {sr.DocumentNumber} - {sr.Reason}";

                    combinedEntries.Add(new HeadLedgerEntryResponse(
                        sr.Id,
                        "sales_return",
                        narrative,
                        debit,
                        credit,
                        credit - debit,
                        sr.ApprovedAt ?? sr.CreatedAt,
                        "Refund"
                    ));
                }
            }

            // 2c. Add local-only Accounts Receipts (e.g. Agent receipts created in Accounts Portal, or unsynced Customer receipts)
            foreach (var r in localReceipts)
            {
                var isSucceededStatus = string.Equals(r.Status, "success", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(r.Status, "approved", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(r.Status, "completed", StringComparison.OrdinalIgnoreCase);
                if (!isSucceededStatus || string.Equals(r.SyncStatus, "Failed", StringComparison.OrdinalIgnoreCase))
                    continue;

                // If synced to Sales Portal, Sales Portal ledger already includes it
                if (!string.IsNullOrEmpty(r.SalesPortalDocumentNumber) || (r.ClientType == "customer" && r.SyncStatus == "Synced"))
                    continue;

                if (!combinedEntries.Any(e => e.Description != null && (e.Description.Contains(r.ReceiptNumber) || (!string.IsNullOrEmpty(r.ReferenceId) && e.Description.Contains(r.ReferenceId)))))
                {
                    combinedEntries.Add(new HeadLedgerEntryResponse(
                        r.Id,
                        "receipt",
                        $"Receipt #{r.ReceiptNumber}: {(string.IsNullOrWhiteSpace(r.Narration) ? "Payment Collection" : r.Narration.Trim())}",
                        0m,
                        r.Amount,
                        r.Amount,
                        r.ReceiptDate ?? r.CreatedAt,
                        r.DestinationType == "bank" ? "bank" : "cash"
                    ));
                }
            }

            // 2d. Fetch approved Head Discounts (non-cash wallet credit) for this headId/recipientId matching recipient type
            var headDiscounts = await dbContext.HeadDiscounts
                .AsNoTracking()
                .Where(d => d.RecipientId == headId &&
                            (d.RecipientType == targetRecipientType || (!isAgent && d.RecipientType == RecipientType.Head)) &&
                            d.Status == FinancialTransactionStatus.Approved)
                .ToListAsync(ct);

            foreach (var hd in headDiscounts)
            {
                string narrative = string.IsNullOrWhiteSpace(hd.Description)
                    ? $"Discount: {hd.DocumentNumber}"
                    : $"Discount: {hd.DocumentNumber} - {hd.Description}";

                combinedEntries.Add(new HeadLedgerEntryResponse(
                    hd.Id,
                    "discount",
                    narrative,
                    0m,
                    hd.Amount,
                    hd.Amount,
                    hd.ApprovedAt ?? hd.RequestedAt,
                    "Discount"
                ));
            }

            // 3. Fetch sales portal ledger (bookings, receipts, sales returns, etc.)
            var matchedSalesReturnIds = new HashSet<long>();
            var matchedHeadDiscountIds = new HashSet<long>();
            try
            {
                const int spPageSize = 5000;
                var spPage = 1;
                var allSalesPortalItems = new List<HeadLedgerEntryResponse>();
                int spTotalCount = 0;

                while (true)
                {
                    var salesPortalLedger = await _salesPortalClient.GetHeadLedgerAsync(headId, type, spPage, spPageSize, ct);
                    var spItems = salesPortalLedger?.Items;
                    if (spItems == null || spItems.Count == 0)
                    {
                        break;
                    }

                    if (spPage == 1)
                    {
                        spTotalCount = salesPortalLedger!.TotalCount;
                    }

                    allSalesPortalItems.AddRange(spItems);
                    if (allSalesPortalItems.Count >= spTotalCount || spItems.Count < spPageSize)
                    {
                        break;
                    }
                    spPage++;
                }

                if (allSalesPortalItems.Count > 0)
                {
                    foreach (var item in allSalesPortalItems)
                    {
                        // Skip sales portal entries that mirror Journal Transfers to prevent duplicate ledger postings
                        if (item.Description != null && (
                            item.Description.StartsWith("Journal Entry", StringComparison.OrdinalIgnoreCase) ||
                            item.Description.StartsWith("Journal Transfer", StringComparison.OrdinalIgnoreCase) ||
                            journalNumbers.Any(jn => item.Description.Contains(jn, StringComparison.OrdinalIgnoreCase))
                        ))
                        {
                            continue;
                        }

                        if (string.Equals(item.Type, "journal_entry", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(item.Type, "journal_transfer", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var typeLower = item.Type?.ToLowerInvariant();
                        bool isBooking = typeLower is "visa" or "flight" or "hotel" or "holiday" or "transport" or "transportation" or "vfs" or "other" or "visa_application" or "flight_booking" or "hotel_booking" or "holiday_package" or "vfs_appointment" or "other_service" or "otherservice";

                        decimal debit = item.Debit;
                        decimal credit = isBooking ? 0m : item.Credit;

                        // Deduplicate approved Sales Returns mirrored into Sales Portal HeadLedgers via CreditHeadWallet
                        if (IsMirroredSalesReturnEntry(item, salesReturns, matchedSalesReturnIds))
                        {
                            continue;
                        }

                        // Deduplicate approved Head Discounts mirrored into Sales Portal HeadLedgers via CreditHeadWallet
                        if (IsMirroredHeadDiscountEntry(item, headDiscounts, matchedHeadDiscountIds))
                        {
                            continue;
                        }

                        // Deduplicate against any existing entry with same receipt document number
                        var docMatch = System.Text.RegularExpressions.Regex.Match(item.Description ?? "", @"TXSRCPT\d+|TXS-ARCPT-[\d-]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (docMatch.Success && combinedEntries.Any(e => e.Description != null && e.Description.Contains(docMatch.Value, StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }

                        if (!combinedEntries.Any(e => e.Id == item.Id && e.Type == item.Type))
                        {
                            combinedEntries.Add(new HeadLedgerEntryResponse(
                                item.Id,
                                item.Type,
                                item.Description,
                                debit,
                                credit,
                                credit - debit,
                                item.CreatedAt,
                                item.PaymentMethod,
                                item.ServiceId,
                                item.ProcessingStatus,
                                item.IsDealClosed,
                                item.DocumentNumber
                            ));
                        }
                    }
                }
            }
            catch
            {
                // Ignore API error
            }

            // Reconcile closing balance with client current wallet balance if history does not match (Requirement 4)
            decimal? targetWallet = null;
            DateTime inceptionDate = DateTime.UtcNow;

            if (isAgent)
            {
                var agentEntity = await dbContext.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == headId, ct);
                if (agentEntity != null)
                {
                    targetWallet = agentEntity.Wallet;
                    inceptionDate = agentEntity.CreatedAt;
                }
            }
            else
            {
                try
                {
                    var headEntity = await _salesPortalClient.GetHeadByIdAsync(headId, ct);
                    if (headEntity != null)
                    {
                        targetWallet = headEntity.Wallet;
                        inceptionDate = headEntity.CreatedAt;
                    }
                }
                catch
                {
                    var fbAgent = await dbContext.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == headId, ct);
                    if (fbAgent != null)
                    {
                        targetWallet = fbAgent.Wallet;
                        inceptionDate = fbAgent.CreatedAt;
                    }
                }
            }

            if (targetWallet.HasValue)
            {
                decimal totalCredits = combinedEntries.Sum(e => e.Credit);
                decimal totalDebits = combinedEntries.Sum(e => e.Debit);
                decimal netHistory = totalCredits - totalDebits;
                decimal diff = targetWallet.Value - netHistory;

                if (Math.Abs(diff) >= 0.001m)
                {
                    if (combinedEntries.Count > 0)
                    {
                        var earliestDate = combinedEntries.Min(e => e.CreatedAt);
                        if (earliestDate < inceptionDate)
                        {
                            inceptionDate = earliestDate.AddSeconds(-1);
                        }
                        else
                        {
                            inceptionDate = inceptionDate.AddSeconds(-1);
                        }
                    }

                    decimal adjDebit = diff < 0 ? Math.Round(-diff, 3, MidpointRounding.AwayFromZero) : 0m;
                    decimal adjCredit = diff > 0 ? Math.Round(diff, 3, MidpointRounding.AwayFromZero) : 0m;

                    combinedEntries.Add(new HeadLedgerEntryResponse(
                        0,
                        "adjustment",
                        "Balance adjustment (legacy)",
                        adjDebit,
                        adjCredit,
                        adjCredit - adjDebit,
                        inceptionDate,
                        "Legacy Adjustment"
                    ));
                }
            }

            await EnrichApprovedSupplierCostsAsync(dbContext, combinedEntries, ct);

            var sorted = combinedEntries.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToList();
            var total = sorted.Count;
            var paginated = sorted.Skip((page - 1) * pageSize).Take(pageSize).ToList();

            return PagedResponse<HeadLedgerEntryResponse>.Create(paginated, total, page, pageSize);
        }

        private static string? NormalizeLedgerBookingServiceKey(string? rawType)
        {
            return (rawType ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "visa" or "visas" or "visa_application" => "visa_application",
                "flight" or "flights" or "flight_booking" => "flight_booking",
                "hotel" or "hotels" or "hotel_booking" => "hotel_booking",
                "holiday" or "holidays" or "holiday_package" => "holiday_package",
                "transport" or "transportation" => "transportation",
                "vfs" or "vfs_appointment" => "vfs_appointment",
                "other" or "otherservice" or "other_service" => "other_service",
                _ => null
            };
        }

        private static async Task EnrichApprovedSupplierCostsAsync(
            AccountsDbContext dbContext,
            List<HeadLedgerEntryResponse> entries,
            CancellationToken ct)
        {
            if (entries.Count == 0) return;

            var bookingMeta = new List<(int Index, string CanonicalService, TransactionReferenceType RefType, long BookingId, string? DocumentNumber, HashSet<string> CandidateRefs)>();
            var seenBookings = new HashSet<(string CanonicalService, long BookingId)>();
            var allCandidateRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var canonicalService = NormalizeLedgerBookingServiceKey(entry.Type);
                if (canonicalService == null) continue;

                long bookingId = entry.ServiceId ?? (entry.Id > 0 ? entry.Id : 0);
                if (bookingId <= 0) continue;

                // Ensure duplicate or split rows for the same booking never double-count supplier cost
                if (!seenBookings.Add((canonicalService, bookingId))) continue;

                var parsedType = TransactionReferenceTypeParser.Normalize(canonicalService);
                if (!parsedType.HasValue) continue;

                var candidateRefs = TransactionReferenceTypeParser.BuildBookingCandidateRefs(canonicalService, bookingId.ToString());
                if (!string.IsNullOrWhiteSpace(entry.DocumentNumber))
                {
                    var trimmedDoc = entry.DocumentNumber.Trim();
                    candidateRefs.Add(trimmedDoc);
                    foreach (var r in TransactionReferenceTypeParser.BuildBookingCandidateRefs(canonicalService, trimmedDoc))
                    {
                        candidateRefs.Add(r);
                    }
                }

                foreach (var r in candidateRefs)
                {
                    allCandidateRefs.Add(r);
                }

                bookingMeta.Add((i, canonicalService, parsedType.Value, bookingId, entry.DocumentNumber?.Trim(), candidateRefs));
            }

            if (bookingMeta.Count == 0 || allCandidateRefs.Count == 0) return;

            var refList = allCandidateRefs.ToList();
            var approvedPayments = await dbContext.SupplierPayments
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                            p.ExternalReference != null &&
                            refList.Contains(p.ExternalReference))
                .Select(p => new { p.Id, p.ExternalReference, p.ServiceType, p.Amount })
                .ToListAsync(ct);

            var costByEntryIndex = new Dictionary<int, decimal>();
            foreach (var b in bookingMeta)
            {
                costByEntryIndex[b.Index] = 0m;
            }

            foreach (var sp in approvedPayments)
            {
                var extRef = sp.ExternalReference!.Trim();
                var matchingEntries = bookingMeta.Where(b => b.CandidateRefs.Contains(extRef)).ToList();
                if (matchingEntries.Count == 0) continue;

                int? targetIndex = null;
                var spServiceType = sp.ServiceType?.Trim();
                var spRefType = TransactionReferenceTypeParser.Normalize(spServiceType);

                if (spRefType.HasValue)
                {
                    var byType = matchingEntries.FirstOrDefault(b => b.RefType == spRefType.Value);
                    if (byType.CandidateRefs != null)
                    {
                        targetIndex = byType.Index;
                    }
                }
                else
                {
                    bool isGovtFee = !string.IsNullOrWhiteSpace(spServiceType) &&
                                     (spServiceType.Equals("Government Fee", StringComparison.OrdinalIgnoreCase) ||
                                      spServiceType.Equals("govt_fee", StringComparison.OrdinalIgnoreCase) ||
                                      spServiceType.Equals("government_fee", StringComparison.OrdinalIgnoreCase) ||
                                      spServiceType.Equals("Govt Fee", StringComparison.OrdinalIgnoreCase));

                    if (isGovtFee)
                    {
                        var exactDocOrVisa = matchingEntries.FirstOrDefault(b =>
                                (!string.IsNullOrWhiteSpace(b.DocumentNumber) && string.Equals(b.DocumentNumber, extRef, StringComparison.OrdinalIgnoreCase)))
                            .CandidateRefs != null
                            ? matchingEntries.First(b => !string.IsNullOrWhiteSpace(b.DocumentNumber) && string.Equals(b.DocumentNumber, extRef, StringComparison.OrdinalIgnoreCase))
                            : matchingEntries.FirstOrDefault(b => b.RefType == TransactionReferenceType.Visa);

                        if (exactDocOrVisa.CandidateRefs != null)
                        {
                            targetIndex = exactDocOrVisa.Index;
                        }
                        else if (matchingEntries.Count == 1)
                        {
                            targetIndex = matchingEntries[0].Index;
                        }
                    }
                    else if (string.IsNullOrWhiteSpace(spServiceType))
                    {
                        var exactDoc = matchingEntries.FirstOrDefault(b =>
                            !string.IsNullOrWhiteSpace(b.DocumentNumber) &&
                            string.Equals(b.DocumentNumber, extRef, StringComparison.OrdinalIgnoreCase));
                        if (exactDoc.CandidateRefs != null)
                        {
                            targetIndex = exactDoc.Index;
                        }
                        else if (matchingEntries.Count == 1)
                        {
                            targetIndex = matchingEntries[0].Index;
                        }
                    }
                }

                if (targetIndex.HasValue)
                {
                    costByEntryIndex[targetIndex.Value] += sp.Amount;
                }
            }

            foreach (var kvp in costByEntryIndex)
            {
                entries[kvp.Key] = entries[kvp.Key] with
                {
                    ApprovedSupplierCost = Math.Round(kvp.Value, 3, MidpointRounding.AwayFromZero)
                };
            }
        }

        private static bool IsMirroredSalesReturnEntry(
            HeadLedgerEntryResponse item,
            List<SalesReturn> approvedSalesReturns,
            HashSet<long> matchedSalesReturnIds)
        {
            if (approvedSalesReturns.Count == 0 || item.Debit != 0m || item.Credit <= 0m)
            {
                return false;
            }

            bool isSalesReturnType = string.Equals(item.Type, "sales_return", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(item.Type, "salesreturn", StringComparison.OrdinalIgnoreCase);
            bool isSalesReturnDesc = item.Description != null &&
                                     (item.Description.StartsWith("Sales Refund:", StringComparison.OrdinalIgnoreCase) ||
                                      item.Description.StartsWith("Sales Return:", StringComparison.OrdinalIgnoreCase));
            if (!isSalesReturnType && !isSalesReturnDesc)
            {
                return false;
            }

            var desc = item.Description ?? string.Empty;
            var candidates = approvedSalesReturns
                .Where(sr => !matchedSalesReturnIds.Contains(sr.Id) && Math.Abs(sr.Amount - item.Credit) < 0.001m)
                .ToList();

            var match = candidates.FirstOrDefault(sr =>
                    (!string.IsNullOrWhiteSpace(sr.DocumentNumber) && desc.Contains(sr.DocumentNumber, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(sr.Reason) && desc.Contains(sr.Reason, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(sr.OriginalSaleReference) && desc.Contains(sr.OriginalSaleReference, StringComparison.OrdinalIgnoreCase)))
                ?? candidates.FirstOrDefault(sr =>
                {
                    var srTimestamp = sr.ApprovedAt ?? sr.CreatedAt;
                    return Math.Abs((item.CreatedAt - srTimestamp).TotalMinutes) <= 5d;
                });

            if (match == null)
            {
                return false;
            }

            matchedSalesReturnIds.Add(match.Id);
            return true;
        }

        private static bool IsMirroredHeadDiscountEntry(
            HeadLedgerEntryResponse item,
            List<HeadDiscount> approvedDiscounts,
            HashSet<long> matchedDiscountIds)
        {
            if (approvedDiscounts.Count == 0 || item.Debit != 0m || item.Credit <= 0m)
            {
                return false;
            }

            bool isDiscountType = string.Equals(item.Type, "discount", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(item.Type, "head_discount", StringComparison.OrdinalIgnoreCase);
            bool isDiscountDesc = item.Description != null &&
                                  (item.Description.StartsWith("Discount", StringComparison.OrdinalIgnoreCase) ||
                                   item.Description.Contains("TXSDISC", StringComparison.OrdinalIgnoreCase));
            if (!isDiscountType && !isDiscountDesc)
            {
                return false;
            }

            var desc = item.Description ?? string.Empty;
            var candidates = approvedDiscounts
                .Where(d => !matchedDiscountIds.Contains(d.Id) && Math.Abs(d.Amount - item.Credit) < 0.001m)
                .ToList();

            var match = candidates.FirstOrDefault(d =>
                    (!string.IsNullOrWhiteSpace(d.DocumentNumber) && desc.Contains(d.DocumentNumber, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(d.Description) && desc.Contains(d.Description, StringComparison.OrdinalIgnoreCase)))
                ?? candidates.FirstOrDefault(d =>
                {
                    var ts = d.ApprovedAt ?? d.RequestedAt;
                    return Math.Abs((item.CreatedAt - ts).TotalMinutes) <= 5d;
                });

            if (match == null)
            {
                return false;
            }

            matchedDiscountIds.Add(match.Id);
            return true;
        }

        public async Task<PagedResponse<LeadSummaryResponse>> GetLeadsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct)
        {
            return await _salesPortalClient.GetLeadsAsync(page, pageSize, status, search, ct);
        }

        public async Task<LeadDetailResponse?> GetLeadByIdAsync(long id, CancellationToken ct)
        {
            return await _salesPortalClient.GetLeadByIdAsync(id, ct);
        }

        public Task<PagedResponse<ReceiptSummaryResponse>> GetReceiptsAsync(int page, int pageSize, string? search, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
            => GetReceiptsAsync(page, pageSize, search, startDate, endDate, null, ct);

        public async Task<PagedResponse<ReceiptSummaryResponse>> GetReceiptsAsync(int page, int pageSize, string? search, DateTime? startDate, DateTime? endDate, long? headId, CancellationToken ct = default)
        {
            pageSize = Math.Clamp(pageSize, 1, 1000);
            page = Math.Max(1, page);

            using var db = _dbContextFactory.CreateDbContext();

            // 1. Fetch remote receipts from Sales Portal (fetch up to 1000 to allow in-memory unified sort & deduplication)
            PagedResponse<ReceiptSummaryResponse>? remotePaged = null;
            try
            {
                remotePaged = await _salesPortalClient.GetReceiptsAsync(1, 1000, search, startDate, endDate, ct);
            }
            catch (Exception ex)
            {
                // Sales Portal call failed; fallback to local
            }

            var remoteItems = remotePaged?.Items?.ToList() ?? new List<ReceiptSummaryResponse>();
            if (!string.IsNullOrWhiteSpace(search) && (!remoteItems.Any()))
            {
                // Fallback attempt: fetch remote receipts without search filter so local enrichment & matching can inspect them
                try
                {
                    var fallbackRemote = await _salesPortalClient.GetReceiptsAsync(1, 1000, null, startDate, endDate, ct);
                    if (fallbackRemote?.Items != null && fallbackRemote.Items.Any())
                    {
                        remoteItems = fallbackRemote.Items.ToList();
                    }
                }
                catch { }
            }

            // 2. Fetch local Customer tracking receipts to enrich remote items and deduplicate
            var localCustomerReceipts = await db.AccountsReceipts.AsNoTracking()
                .Where(r => r.ReceiptCategory == ReceiptCategory.ClientWallet && r.ClientType == "customer")
                .ToListAsync(ct);

            var localBySpDoc = localCustomerReceipts
                .Where(r => !string.IsNullOrEmpty(r.SalesPortalDocumentNumber))
                .ToDictionary(r => r.SalesPortalDocumentNumber!, r => r, StringComparer.OrdinalIgnoreCase);

            var localBySpId = localCustomerReceipts
                .Where(r => !string.IsNullOrEmpty(r.SalesPortalReceiptId))
                .ToDictionary(r => r.SalesPortalReceiptId!, r => r, StringComparer.OrdinalIgnoreCase);

            var localByReceiptNo = localCustomerReceipts
                .Where(r => !string.IsNullOrEmpty(r.ReceiptNumber))
                .ToDictionary(r => r.ReceiptNumber!, r => r, StringComparer.OrdinalIgnoreCase);

            var localByExtRef = localCustomerReceipts
                .ToDictionary(r => $"ARCPT-{r.Id}", r => r, StringComparer.OrdinalIgnoreCase);

            // Fetch agents for agent name resolution
            var agentIds = remoteItems.Where(x => x.AgentId.HasValue).Select(x => x.AgentId!.Value).Distinct().ToList();
            var agentsDict = agentIds.Any()
                ? await db.Agents.AsNoTracking()
                    .Where(a => agentIds.Contains(a.Id))
                    .ToDictionaryAsync(a => a.Id, a => a.GetFullName(), ct)
                : new Dictionary<long, string>();

            var enrichedRemote = new List<ReceiptSummaryResponse>();
            foreach (var item in remoteItems)
            {
                var cur = item;
                if (cur.AgentId.HasValue && agentsDict.TryGetValue(cur.AgentId.Value, out var agentName))
                {
                    cur = cur with { HeadName = agentName, AgentName = agentName, ClientType = "agent" };
                }

                AccountsReceipt? matched = null;
                if (!string.IsNullOrEmpty(cur.DocumentNumber) && localBySpDoc.TryGetValue(cur.DocumentNumber, out matched)) { }
                else if (!string.IsNullOrEmpty(cur.ReceiptId) && localBySpId.TryGetValue(cur.ReceiptId, out matched)) { }
                else if (!string.IsNullOrEmpty(cur.ReceiptId) && localByExtRef.TryGetValue(cur.ReceiptId, out matched)) { }
                else if (!string.IsNullOrEmpty(cur.DocumentNumber) && localByReceiptNo.TryGetValue(cur.DocumentNumber, out matched)) { }

                if (matched != null)
                {
                    enrichedRemote.Add(cur with
                    {
                        Source = "Accounts",
                        SyncStatus = "Synced",
                        SalesmanName = cur.SalesmanName ?? matched.SalesmanName,
                        HeadName = !string.IsNullOrWhiteSpace(cur.HeadName) ? cur.HeadName : matched.ClientName,
                        HeadId = cur.HeadId ?? matched.HeadId,
                        AccountsReceiptId = matched.Id
                    });
                }
                else
                {
                    enrichedRemote.Add(cur with
                    {
                        Source = "Salesman",
                        SyncStatus = null
                    });
                }
            }

            // 3. Query local Agent client receipts AND unsynced (PendingSync/Failed) Customer receipts
            var localQuery = db.AccountsReceipts.AsNoTracking()
                .Include(r => r.DestinationAccount)
                .Include(r => r.DestinationBank)
                .Where(r => r.ReceiptCategory == ReceiptCategory.ClientWallet && (r.ClientType == "agent" || (r.ClientType == "customer" && r.SyncStatus != "Synced")))
                .AsQueryable();

            var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
            if (startUtc.HasValue) localQuery = localQuery.Where(t => (t.ReceiptDate ?? t.CreatedAt) >= startUtc.Value);
            if (endUtc.HasValue) localQuery = localQuery.Where(t => (t.ReceiptDate ?? t.CreatedAt) <= endUtc.Value);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                localQuery = localQuery.Where(t =>
                    EF.Functions.Like(t.ReceiptNumber, $"%{s}%") ||
                    EF.Functions.Like(t.ReferenceId, $"%{s}%") ||
                    (t.Narration != null && EF.Functions.Like(t.Narration, $"%{s}%")) ||
                    (t.SalesmanName != null && EF.Functions.Like(t.SalesmanName, $"%{s}%")) ||
                    (t.ClientName != null && EF.Functions.Like(t.ClientName, $"%{s}%")) ||
                    (t.SalesPortalDocumentNumber != null && EF.Functions.Like(t.SalesPortalDocumentNumber, $"%{s}%")));
            }

            var localItems = await localQuery.ToListAsync(ct);

            var localSummaries = localItems.Select(r => new ReceiptSummaryResponse(
                Id: r.Id,
                ReceiptId: r.ReceiptNumber,
                HeadName: r.ClientName,
                ClientType: r.ClientType,
                AgentName: r.ClientType == "agent" ? r.ClientName : null,
                Service: "wallet_deposit",
                Amount: r.Amount,
                PaymentMode: r.DestinationType == "bank" ? "online" : "cash",
                Status: r.ClientType == "customer"
                    ? (r.SyncStatus == "Failed" ? "failed" : (r.Status ?? "pending"))
                    : (r.Status ?? "success"),
                CreatedAt: r.ReceiptDate ?? r.CreatedAt,
                AgentId: r.AgentId,
                DocumentNumber: r.ReceiptNumber,
                SalesmanName: r.SalesmanName,
                Source: "Accounts",
                SyncStatus: r.SyncStatus ?? "Synced",
                FailureReason: r.FailureReason,
                AccountsReceiptId: r.Id,
                DestinationAccountId: r.DestinationAccountId,
                DestinationAccountName: r.DestinationType == "bank" ? r.DestinationBank?.BankName : r.DestinationAccount?.Name,
                HeadId: r.HeadId
            )).ToList();

            // 4. Merge and deduplicate
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var mergedList = new List<ReceiptSummaryResponse>();

            foreach (var item in enrichedRemote)
            {
                var docKey = item.DocumentNumber;
                var rIdKey = item.ReceiptId;
                if (!string.IsNullOrEmpty(docKey)) seenKeys.Add(docKey);
                if (!string.IsNullOrEmpty(rIdKey)) seenKeys.Add(rIdKey);
                if (item.AccountsReceiptId.HasValue) seenKeys.Add($"ACID-{item.AccountsReceiptId.Value}");

                mergedList.Add(item);
            }

            foreach (var item in localSummaries)
            {
                var docKey = item.DocumentNumber;
                var rIdKey = item.ReceiptId;
                var acidKey = item.AccountsReceiptId.HasValue ? $"ACID-{item.AccountsReceiptId.Value}" : null;

                bool isDup = (!string.IsNullOrEmpty(docKey) && seenKeys.Contains(docKey)) ||
                             (!string.IsNullOrEmpty(rIdKey) && seenKeys.Contains(rIdKey)) ||
                             (acidKey != null && seenKeys.Contains(acidKey));

                if (!isDup)
                {
                    if (!string.IsNullOrEmpty(docKey)) seenKeys.Add(docKey);
                    if (!string.IsNullOrEmpty(rIdKey)) seenKeys.Add(rIdKey);
                    if (acidKey != null) seenKeys.Add(acidKey);
                    mergedList.Add(item);
                }
            }

            // 5. Filter by head/agent if requested
            if (headId.HasValue && headId.Value > 0)
            {
                mergedList = mergedList.Where(r => r.HeadId == headId.Value || r.AgentId == headId.Value).ToList();
            }

            // 6. Apply unified in-memory filter if search term was provided
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                mergedList = mergedList.Where(r =>
                    (r.DocumentNumber != null && r.DocumentNumber.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.ReceiptId != null && r.ReceiptId.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.HeadName != null && r.HeadName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.AgentName != null && r.AgentName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.SalesmanName != null && r.SalesmanName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.Service != null && r.Service.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.PaymentMode != null && r.PaymentMode.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.Status != null && r.Status.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.SyncStatus != null && r.SyncStatus.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    r.Id.ToString().Contains(term) ||
                    (r.AccountsReceiptId.HasValue && r.AccountsReceiptId.Value.ToString().Contains(term))
                ).ToList();
            }

            // 6. Sort by date descending and paginate
            var sortedList = mergedList
                .OrderByDescending(r => r.CreatedAt)
                .ToList();

            var totalCount = sortedList.Count;
            var pagedItems = sortedList
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            return PagedResponse<ReceiptSummaryResponse>.Create(pagedItems, totalCount, page, pageSize);
        }

        private static ReceiptDetailResponse MapAccountsReceiptToDetailResponse(
            AccountsReceipt localReceipt,
            string? bankNameOverride = null,
            string? cashAccountNameOverride = null)
        {
            var isBank = string.Equals(localReceipt.DestinationType, "bank", StringComparison.OrdinalIgnoreCase);
            var resolvedBankName = bankNameOverride ?? localReceipt.DestinationBank?.BankName;
            var resolvedCashName = cashAccountNameOverride ?? localReceipt.DestinationAccount?.Name;
            var isGeneral = localReceipt.ReceiptCategory == ReceiptCategory.General ||
                            string.Equals(localReceipt.ClientType, "general", StringComparison.OrdinalIgnoreCase);
            var isAgent = string.Equals(localReceipt.ClientType, "agent", StringComparison.OrdinalIgnoreCase);

            return new ReceiptDetailResponse(
                Id: localReceipt.Id,
                ReceiptId: localReceipt.SalesPortalReceiptId ?? localReceipt.ReceiptNumber,
                HeadName: isGeneral
                    ? (isBank ? (resolvedBankName ?? "Bank Account") : (resolvedCashName ?? "Cash Drawer"))
                    : localReceipt.ClientName,
                ClientType: localReceipt.ClientType,
                AgentName: isAgent ? localReceipt.ClientName : null,
                Service: isGeneral ? "accounts_receipt" : "wallet_deposit",
                Amount: localReceipt.Amount,
                PaymentMode: isBank ? "online" : "cash",
                Status: localReceipt.Status,
                CreatedAt: localReceipt.ReceiptDate ?? localReceipt.CreatedAt,
                Narration: string.IsNullOrWhiteSpace(localReceipt.Narration) ? "Payment Collection" : localReceipt.Narration,
                HeadId: localReceipt.HeadId,
                BookingId: null,
                BankId: localReceipt.DestinationBankId,
                BankName: isBank ? resolvedBankName : resolvedCashName,
                PaymentProof: localReceipt.PaymentProof,
                PaymentReference: localReceipt.ReferenceId,
                AgentId: localReceipt.AgentId,
                DocumentNumber: localReceipt.SalesPortalDocumentNumber ?? localReceipt.ReceiptNumber,
                SalesmanName: localReceipt.SalesmanName,
                Source: "Accounts",
                SyncStatus: localReceipt.SyncStatus,
                FailureReason: localReceipt.FailureReason,
                AccountsReceiptId: localReceipt.Id,
                DestinationAccountId: localReceipt.DestinationAccountId,
                DestinationAccountName: resolvedCashName
            );
        }

        public async Task<ReceiptDetailResponse?> GetAccountsReceiptByIdAsync(long id, CancellationToken ct = default)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var localReceipt = await db.AccountsReceipts.AsNoTracking()
                .Include(r => r.DestinationAccount)
                .Include(r => r.DestinationBank)
                .FirstOrDefaultAsync(r => r.Id == id, ct);

            if (localReceipt == null) return null;

            var detail = MapAccountsReceiptToDetailResponse(localReceipt);
            return await AttachAccountsReceiptNarrationAsync(db, localReceipt, detail, ct);
        }

        private static async Task<ReceiptDetailResponse> AttachAccountsReceiptNarrationAsync(
            AccountsDbContext db,
            AccountsReceipt localReceipt,
            ReceiptDetailResponse detail,
            CancellationToken ct)
        {
            var status = (localReceipt.Status ?? "").Trim().ToLowerInvariant();
            if (status != "success" && status != "approved" && status != "posted")
                return detail;

            var refId = localReceipt.ReferenceId;
            var recNo = localReceipt.ReceiptNumber;
            var spDocNo = localReceipt.SalesPortalDocumentNumber;

            var linkedDesc = await db.Transactions.AsNoTracking()
                .Where(t => t.TransactionType == Domain.Enums.FinancialTransactionType.Incoming
                    && t.Status != Domain.Enums.FinancialTransactionStatus.Rejected
                    && (
                        (!string.IsNullOrEmpty(refId) && t.ReferenceId == refId) ||
                        (!string.IsNullOrEmpty(recNo) && t.Description != null && t.Description.Contains(recNo)) ||
                        (!string.IsNullOrEmpty(spDocNo) && t.Description != null && t.Description.Contains(spDocNo))
                    ))
                .OrderByDescending(t => t.Id)
                .Select(t => t.Description)
                .FirstOrDefaultAsync(ct);

            return string.IsNullOrWhiteSpace(linkedDesc)
                ? detail
                : detail with { AccountantNarration = linkedDesc };
        }

        public async Task<ReceiptDetailResponse?> GetReceiptByIdentifierAsync(string identifier, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(identifier)) return null;

            identifier = identifier.Trim();

            if (identifier.StartsWith("ARCPT-", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(identifier.Substring(6), out var arcptId))
            {
                var localByPrefix = await GetAccountsReceiptByIdAsync(arcptId, ct);
                if (localByPrefix != null) return localByPrefix;
            }

            // 1. If numeric, attempt standard GetReceiptByIdAsync first
            if (long.TryParse(identifier, out var id))
            {
                var byId = await GetReceiptByIdAsync(id, ct);
                if (byId != null) return byId;
            }

            // 2. Query local AccountsReceipts by ReceiptNumber, SalesPortalDocumentNumber, ReferenceId, or "ARCPT-{Id}"
            using var db = _dbContextFactory.CreateDbContext();
            var localReceipt = await db.AccountsReceipts.AsNoTracking()
                .Include(r => r.DestinationAccount)
                .Include(r => r.DestinationBank)
                .FirstOrDefaultAsync(r =>
                    r.ReceiptNumber == identifier ||
                    r.SalesPortalDocumentNumber == identifier ||
                    r.ReferenceId == identifier ||
                    ("ARCPT-" + r.Id) == identifier, ct);

            if (localReceipt != null)
            {
                return await AttachAccountsReceiptNarrationAsync(db, localReceipt, MapAccountsReceiptToDetailResponse(localReceipt), ct);
            }

            // 3. Search remote receipts in Sales Portal by identifier
            try
            {
                var remotePaged = await _salesPortalClient.GetReceiptsAsync(1, 20, identifier, null, null, ct);
                if (remotePaged?.Items != null)
                {
                    var match = remotePaged.Items.FirstOrDefault(r =>
                        string.Equals(r.DocumentNumber, identifier, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(r.ReceiptId, identifier, StringComparison.OrdinalIgnoreCase) ||
                        r.Id.ToString() == identifier);

                    if (match != null)
                    {
                        return await GetReceiptByIdAsync(match.Id, ct);
                    }
                }
            }
            catch
            {
                // Sales portal lookup failed
            }

            return null;
        }

        public async Task<ReceiptDetailResponse?> GetReceiptByIdAsync(long id, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();

            // Check local AccountsReceipts first if id corresponds to an Agent receipt or unsynced Customer receipt
            var localReceipt = await db.AccountsReceipts.AsNoTracking()
                .Include(r => r.DestinationAccount)
                .Include(r => r.DestinationBank)
                .FirstOrDefaultAsync(r => r.Id == id && (r.ClientType == "agent" || r.SyncStatus != "Synced"), ct);

            if (localReceipt != null)
            {
                return await AttachAccountsReceiptNarrationAsync(db, localReceipt, MapAccountsReceiptToDetailResponse(localReceipt), ct);
            }

            // Otherwise, fetch from Sales Portal
            ReceiptDetailResponse? receipt = null;
            try
            {
                receipt = await _salesPortalClient.GetReceiptByIdAsync(id, ct);
            }
            catch (Exception ex)
            {
                // Sales Portal call failed; fallback to local
            }

            if (receipt == null)
            {
                // Fallback: check any local AccountsReceipt
                var anyLocal = await db.AccountsReceipts.AsNoTracking()
                    .Include(r => r.DestinationAccount)
                    .Include(r => r.DestinationBank)
                    .FirstOrDefaultAsync(r => r.Id == id, ct);

                if (anyLocal != null)
                {
                    return await AttachAccountsReceiptNarrationAsync(db, anyLocal, MapAccountsReceiptToDetailResponse(anyLocal), ct);
                }

                return null;
            }

            // Check if this Sales Portal receipt was created from AccountsPortal
            var matchedLocal = await db.AccountsReceipts.AsNoTracking()
                .FirstOrDefaultAsync(r => r.SalesPortalReceiptId == receipt.ReceiptId ||
                                          r.SalesPortalDocumentNumber == receipt.DocumentNumber ||
                                          (r.ReceiptNumber != null && r.ReceiptNumber == receipt.DocumentNumber), ct);

            if (matchedLocal != null)
            {
                receipt = receipt with
                {
                    Source = "Accounts",
                    SyncStatus = "Synced",
                    SalesmanName = receipt.SalesmanName ?? matchedLocal.SalesmanName,
                    HeadName = !string.IsNullOrWhiteSpace(receipt.HeadName) ? receipt.HeadName : matchedLocal.ClientName,
                    AccountsReceiptId = matchedLocal.Id,
                    PaymentReference = !string.IsNullOrWhiteSpace(receipt.PaymentReference) ? receipt.PaymentReference : matchedLocal.ReferenceId
                };
            }
            else
            {
                receipt = receipt with
                {
                    Source = "Salesman",
                    SyncStatus = null
                };
            }

            if (receipt.AgentId.HasValue)
            {
                var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == receipt.AgentId.Value, ct);
                if (agent != null)
                {
                    var agentName = agent.GetFullName();
                    receipt = receipt with { HeadName = agentName, AgentName = agentName, ClientType = "agent" };
                }
            }

            var receiptIdStr = receipt.Id.ToString();
            var matchedLocalRef = matchedLocal?.ReferenceId;
            var linkedTx = await db.Transactions.AsNoTracking()
                .Where(t => t.TransactionType == Domain.Enums.FinancialTransactionType.Incoming
                    && t.Status != Domain.Enums.FinancialTransactionStatus.Rejected
                    && (
                        (!string.IsNullOrEmpty(receipt.DocumentNumber) && t.Description != null && t.Description.Contains(receipt.DocumentNumber)) ||
                        (!string.IsNullOrEmpty(receipt.ReceiptId) && t.Description != null && t.Description.Contains(receipt.ReceiptId)) ||
                        t.ReferenceId == receiptIdStr ||
                        (!string.IsNullOrEmpty(receipt.PaymentReference) && t.ReferenceId == receipt.PaymentReference) ||
                        (!string.IsNullOrEmpty(matchedLocalRef) && t.ReferenceId == matchedLocalRef)
                    ))
                .OrderByDescending(t => t.Id)
                .Select(t => new { t.DestinationAccountId, t.DestinationBankId, t.Description })
                .FirstOrDefaultAsync(ct);

            if (linkedTx != null && !string.IsNullOrWhiteSpace(linkedTx.Description))
            {
                receipt = receipt with { AccountantNarration = linkedTx.Description };
            }

            if (string.Equals(receipt.PaymentMode, "cash", StringComparison.OrdinalIgnoreCase))
            {
                if (linkedTx?.DestinationAccountId.HasValue == true)
                {
                    var accName = await db.Accounts.AsNoTracking()
                        .Where(a => a.Id == linkedTx.DestinationAccountId.Value)
                        .Select(a => a.Name)
                        .FirstOrDefaultAsync(ct);

                    if (!string.IsNullOrWhiteSpace(accName))
                    {
                        receipt = receipt with
                        {
                            BankName = accName,
                            DestinationAccountId = linkedTx.DestinationAccountId.Value,
                            DestinationAccountName = accName
                        };
                    }
                }
                else if (matchedLocal != null && matchedLocal.DestinationAccountId.HasValue)
                {
                    var accName = await db.Accounts.AsNoTracking()
                        .Where(a => a.Id == matchedLocal.DestinationAccountId.Value)
                        .Select(a => a.Name)
                        .FirstOrDefaultAsync(ct);

                    receipt = receipt with
                    {
                        BankName = accName ?? receipt.BankName,
                        DestinationAccountId = matchedLocal.DestinationAccountId,
                        DestinationAccountName = accName
                    };
                }
            }
            else if (IsBankOrOnlinePayment(receipt.PaymentMode) && (!receipt.BankId.HasValue || string.IsNullOrWhiteSpace(receipt.BankName)))
            {
                if (linkedTx?.DestinationBankId.HasValue == true)
                {
                    var bName = await db.Banks.AsNoTracking()
                        .Where(b => b.Id == linkedTx.DestinationBankId.Value)
                        .Select(b => b.BankName)
                        .FirstOrDefaultAsync(ct);

                    if (!string.IsNullOrWhiteSpace(bName))
                    {
                        receipt = receipt with
                        {
                            BankId = linkedTx.DestinationBankId.Value,
                            BankName = bName
                        };
                    }
                }
            }

            return receipt;
        }

        public async Task<ReceiptPendingSummaryResponse> GetReceiptsPendingSummaryAsync(CancellationToken ct = default)
        {
            var salesTask = GetReceiptsAsync(1, 1000, null, null, null, ct);
            var accountsCount = 0;

            try
            {
                using var db = _dbContextFactory.CreateDbContext();
                accountsCount = await db.AccountsReceipts.AsNoTracking()
                    .CountAsync(t => t.ReceiptCategory == ReceiptCategory.General && t.Status != null && t.Status.ToLower() == "pending", ct);
            }
            catch { }

            var salesPaged = await salesTask;
            var salesPending = salesPaged.Items.Count(r =>
                string.Equals(r.Status, "pending", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.SyncStatus, "PendingSync", StringComparison.OrdinalIgnoreCase));

            return new ReceiptPendingSummaryResponse(
                SalesPortalPendingCount: salesPending,
                AccountsPortalPendingCount: accountsCount,
                TotalPendingCount: salesPending + accountsCount
            );
        }

        public async Task<PagedResponse<AccountsReceiptSummaryDto>> GetAccountsReceiptsAsync(
            int page,
            int pageSize,
            string? search,
            DateTime? startDate = null,
            DateTime? endDate = null,
            string? status = null,
            bool includeAllCategories = false,
            CancellationToken ct = default)
        {
            pageSize = Math.Clamp(pageSize, 1, 1000);
            page = Math.Max(1, page);

            using var db = _dbContextFactory.CreateDbContext();

            var query = db.AccountsReceipts.AsNoTracking()
                .Include(r => r.DestinationAccount)
                .Include(r => r.DestinationBank)
                .AsQueryable();

            if (!includeAllCategories)
            {
                query = query.Where(t => t.ReceiptCategory == ReceiptCategory.General);
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                var sNorm = status.Trim().ToLowerInvariant();
                if (sNorm == "pending")
                {
                    query = query.Where(t => t.Status != null && t.Status.ToLower() == "pending");
                }
                else if (sNorm == "approved" || sNorm == "posted" || sNorm == "success")
                {
                    query = query.Where(t => t.Status != null && (t.Status.ToLower() == "success" || t.Status.ToLower() == "posted" || t.Status.ToLower() == "approved"));
                }
                else if (sNorm == "rejected" || sNorm == "failed")
                {
                    query = query.Where(t => t.Status != null && t.Status.ToLower() == sNorm);
                }
            }

            var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
            if (startUtc.HasValue) query = query.Where(t => t.CreatedAt >= startUtc.Value);
            if (endUtc.HasValue) query = query.Where(t => t.CreatedAt <= endUtc.Value);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                query = query.Where(t => EF.Functions.Like(t.ReceiptNumber, $"%{s}%") ||
                                         EF.Functions.Like(t.ReferenceId, $"%{s}%") ||
                                         (t.Narration != null && EF.Functions.Like(t.Narration, $"%{s}%")) ||
                                         (t.DestinationAccount != null && EF.Functions.Like(t.DestinationAccount.Name, $"%{s}%")) ||
                                         (t.DestinationBank != null && EF.Functions.Like(t.DestinationBank.BankName, $"%{s}%")) ||
                                         (t.ClientName != null && EF.Functions.Like(t.ClientName, $"%{s}%")) ||
                                         (t.SalesmanName != null && EF.Functions.Like(t.SalesmanName, $"%{s}%")) ||
                                         (t.SalesPortalDocumentNumber != null && EF.Functions.Like(t.SalesPortalDocumentNumber, $"%{s}%")) ||
                                         (t.DestinationType != null && EF.Functions.Like(t.DestinationType, $"%{s}%")));
            }

            var totalCount = await query.CountAsync(ct);
            var items = await query
                .OrderByDescending(t => t.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct);

            var creatorIds = items.Select(t => t.CreatedByUserId).Distinct().ToList();
            var creatorNames = creatorIds.Any()
                ? await db.Users.AsNoTracking()
                    .Where(u => creatorIds.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => u.Name ?? u.Email, ct)
                : new Dictionary<long, string>();

            var dtos = items.Select(t => new AccountsReceiptSummaryDto(
                Id: t.Id,
                ReferenceId: t.ReferenceId,
                DocumentNumber: t.ReceiptNumber,
                DestinationAccountId: t.DestinationAccountId,
                DestinationAccountName: t.DestinationAccount?.Name,
                DestinationBankId: t.DestinationBankId,
                DestinationBankName: t.DestinationBank?.BankName,
                PaymentMethod: t.DestinationType == "bank" ? "bank" : "cash",
                Amount: t.Amount,
                Description: t.Narration,
                Status: t.Status,
                CreatedAt: t.CreatedAt,
                CreatedByUserName: creatorNames.TryGetValue(t.CreatedByUserId, out var cName) ? cName : null,
                SalesmanId: t.SalesmanId,
                SalesmanName: t.SalesmanName,
                ClientType: t.ClientType,
                HeadId: t.HeadId,
                AgentId: t.AgentId,
                ClientName: t.ClientName,
                SyncStatus: t.SyncStatus,
                SalesPortalReceiptId: t.SalesPortalReceiptId,
                SalesPortalDocumentNumber: t.SalesPortalDocumentNumber,
                FailureReason: t.FailureReason,
                ReceiptDate: t.ReceiptDate,
                ReceiptCategory: t.ReceiptCategory.ToString()
            )).ToList();

            return PagedResponse<AccountsReceiptSummaryDto>.Create(dtos, totalCount, page, pageSize);
        }

        private static string[] GetServiceTypeAliases(string serviceType)
        {
            var lower = (serviceType ?? string.Empty).ToLowerInvariant().Replace("-", "_");
            var baseAliases = lower switch
            {
                "hotels" or "hotel_booking" or "hotel" => new[] { "hotels", "hotel_booking", "hotel", "Hotels", "Hotel_Booking", "HOTELS", "HOTEL", "HOTEL_BOOKING" },
                "flights" or "flight_booking" or "flight" => new[] { "flights", "flight_booking", "flight", "Flights", "Flight_Booking", "FLIGHTS", "FLIGHT", "FLIGHT_BOOKING" },
                "visa" or "visa_application" => new[] { "visa", "visa_application", "Visa", "Visa_Application", "VISA", "VISA_APPLICATION" },
                "vfs" or "vfs_appointment" => new[] { "vfs", "vfs_appointment", "Vfs", "Vfs_Appointment", "VFS", "VFS_APPOINTMENT" },
                "holiday" or "holiday_package" or "holiday_packages" or "holiday-packages" => new[] { "holiday", "holiday_package", "holiday_packages", "holiday-packages", "Holiday", "Holiday_Package", "HOLIDAY", "HOLIDAY_PACKAGE" },
                "transportation" => new[] { "transportation", "Transportation", "TRANSPORTATION", "TRANSPORT", "transport" },
                "other_services" or "other_service" or "other-services" => new[] { "other_services", "other_service", "other-services", "Other_Service", "Other-Services", "OTHER", "OTHER_SERVICES" },
                _ => new[] { serviceType ?? string.Empty, lower, lower.ToUpperInvariant() }
            };
            return baseAliases.Concat(new[] { "Government Fee", "govt_fee", "government_fee", "Govt Fee", "GOVT_FEE" }).ToArray();
        }

        // BFF helper to aggregate all financial context for a booking
        private async Task<SalesEntryDetailResponse<TDetail>?> AggregateBookingDetailAsync<TDetail>(
            long bookingId,
            string serviceType,
            TransactionReferenceType referenceType,
            Task<TDetail?> salesDetailTask,
            CancellationToken ct) where TDetail : class
        {
            var bookingIdStr = bookingId.ToString();
            var aliases = GetServiceTypeAliases(serviceType);

            // Run the local Accounts DB queries sequentially on its own DbContext in a Task,
            // in parallel with the Sales Portal HTTP call (salesDetailTask)
            var accountsQueryTask = Task.Run(async () =>
            {
                using var localDb = _dbContextFactory.CreateDbContext();

                var sp = await localDb.SupplierPayments
                    .AsNoTracking()
                    .Where(p => p.ExternalReference == bookingIdStr && (p.ServiceType == null || aliases.Contains(p.ServiceType)))
                    .ToListAsync(ct);

                var sr = await localDb.SalesReturns
                    .AsNoTracking()
                    .Where(r => (r.OriginalSaleReference == bookingIdStr || r.ExternalReference == bookingIdStr) && (r.ServiceType == null || aliases.Contains(r.ServiceType)))
                    .ToListAsync(ct);

                var pr = await localDb.PurchaseReturns
                    .AsNoTracking()
                    .Where(r => (r.OriginalPurchaseReference == bookingIdStr || r.ExternalReference == bookingIdStr) && (r.ServiceType == null || aliases.Contains(r.ServiceType)))
                    .ToListAsync(ct);

                var tx = await localDb.Transactions
                    .AsNoTracking()
                    .Where(t => t.ReferenceId == bookingIdStr && t.ReferenceType == referenceType)
                    .Select(t => t.Id)
                    .ToListAsync(ct);

                return (sp, sr, pr, tx);
            }, ct);

            // Await both Sales Portal HTTP call and local DB queries in parallel
            await Task.WhenAll(salesDetailTask, accountsQueryTask);

            var salesDetail = await salesDetailTask;
            if (salesDetail == null) return null;

            var (rawSupplierPayments, rawSalesReturns, rawPurchaseReturns, rawTxIds) = await accountsQueryTask;
            var txIds = rawTxIds.ToList();

            var docNumProp = salesDetail.GetType().GetProperty("DocumentNumber");
            var docNumber = docNumProp?.GetValue(salesDetail)?.ToString();
            var hasDocNum = !string.IsNullOrEmpty(docNumber) && docNumber != bookingIdStr;

            using var dbCtx = _dbContextFactory.CreateDbContext();

            // If booking has a DocumentNumber different from the numeric ID,
            // do a supplemental lookup sequentially to catch records stored by doc number
            if (hasDocNum)
            {
                var spByDoc = await dbCtx.SupplierPayments
                    .AsNoTracking()
                    .Where(p => p.ExternalReference == docNumber && (p.ServiceType == null || aliases.Contains(p.ServiceType)))
                    .ToListAsync(ct);
                rawSupplierPayments = rawSupplierPayments
                    .Concat(spByDoc.Where(d => rawSupplierPayments.All(e => e.Id != d.Id))).ToList();

                var srByDoc = await dbCtx.SalesReturns
                    .AsNoTracking()
                    .Where(r => (r.OriginalSaleReference == docNumber || r.ExternalReference == docNumber) && (r.ServiceType == null || aliases.Contains(r.ServiceType)))
                    .ToListAsync(ct);
                rawSalesReturns = rawSalesReturns
                    .Concat(srByDoc.Where(d => rawSalesReturns.All(e => e.Id != d.Id))).ToList();

                var prByDoc = await dbCtx.PurchaseReturns
                    .AsNoTracking()
                    .Where(r => (r.OriginalPurchaseReference == docNumber || r.ExternalReference == docNumber) && (r.ServiceType == null || aliases.Contains(r.ServiceType)))
                    .ToListAsync(ct);
                rawPurchaseReturns = rawPurchaseReturns
                    .Concat(prByDoc.Where(d => rawPurchaseReturns.All(e => e.Id != d.Id))).ToList();

                var txByDoc = await dbCtx.Transactions
                    .AsNoTracking()
                    .Where(t => t.ReferenceId == docNumber && t.ReferenceType == referenceType)
                    .Select(t => t.Id)
                    .ToListAsync(ct);
                txIds = txIds.Concat(txByDoc.Where(id => !txIds.Contains(id))).ToList();
            }

            var spPaymentIdStrs = rawSupplierPayments.Select(p => p.Id.ToString()).ToList();

            var outboxMessages = spPaymentIdStrs.Any()
                ? await dbCtx.OutboxMessages
                    .AsNoTracking()
                    .Where(m => m.MessageType == "SupplierCostSync" && m.AggregateType == "SupplierPayment" && spPaymentIdStrs.Contains(m.AggregateId))
                    .Select(m => new OutboxMessageDto(
                        m.Id,
                        m.MessageType,
                        m.AggregateType,
                        m.AggregateId,
                        m.Status,
                        m.CorrelationId,
                        m.AvailableAt
                    ))
                    .ToListAsync(ct)
                : new List<OutboxMessageDto>();

            var spUserIds = rawSupplierPayments.Select(p => p.RequestedByUserId).Distinct().ToList();
            var spBankIds = rawSupplierPayments.Where(p => p.SourceBankId.HasValue).Select(p => p.SourceBankId!.Value).Distinct().ToList();
            var spAccountIds = rawSupplierPayments.Where(p => p.SourceAccountId.HasValue).Select(p => p.SourceAccountId!.Value).Distinct().ToList();

            var spUsers = spUserIds.Any()
                ? await dbCtx.Users.AsNoTracking().Where(u => spUserIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct)
                : new Dictionary<long, string>();

            var spBanks = spBankIds.Any()
                ? await dbCtx.Banks.AsNoTracking().Where(b => spBankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.BankName, ct)
                : new Dictionary<long, string>();

            var spAccounts = spAccountIds.Any()
                ? await dbCtx.Accounts.AsNoTracking().Where(a => spAccountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct)
                : new Dictionary<long, string>();

            var supplierPayments = rawSupplierPayments.Select(p => new SupplierPaymentResponse(
                p.Id,
                p.SupplierId,
                p.Amount,
                p.Currency,
                p.PaymentMethod.ToString(),
                p.SourceType,
                p.SourceBankId,
                p.SourceAccountId,
                p.ReferenceNumber,
                p.ExternalReference,
                p.Description,
                p.Status.ToString(),
                p.RequestedByUserId,
                p.RequestedAt,
                p.ApprovedByUserId,
                p.ApprovedAt,
                p.RejectedByUserId,
                p.RejectedAt,
                p.RejectionReason,
                p.CorrelationId,
                p.CreatedAt,
                p.UpdatedAt,
                p.RowVersion != null ? Convert.ToBase64String(p.RowVersion) : null,
                !string.IsNullOrWhiteSpace(p.SalesFeeRowKey) || p.ServiceType == "Government Fee" || p.ServiceType == "govt_fee" || (p.Description != null && p.Description.Contains("Government")) ? "Operator" : (spUsers.TryGetValue(p.RequestedByUserId, out var uName) ? uName : null),
                p.SourceBankId.HasValue && spBanks.TryGetValue(p.SourceBankId.Value, out var bName) ? bName : null,
                p.SourceAccountId.HasValue && spAccounts.TryGetValue(p.SourceAccountId.Value, out var aName) ? aName : null,
                p.ServiceType,
                p.DocumentNumber,
                p.IsWalkIn,
                p.SupplierName,
                p.CancelledByUserId,
                p.CancelledAt,
                p.CancellationReason
            )).ToList();

            var srRecipientNames = new Dictionary<(RecipientType, long), string>();
            var srAgentIds = rawSalesReturns.Where(r => r.RecipientType == RecipientType.Agent && r.RecipientId > 0).Select(r => r.RecipientId).Distinct().ToList();
            if (srAgentIds.Any())
            {
                var srAgents = await dbCtx.Agents.AsNoTracking().Where(a => srAgentIds.Contains(a.Id)).Select(a => new { a.Id, a.FirstName, a.LastName }).ToListAsync(ct);
                foreach (var a in srAgents)
                {
                    var name = $"{a.FirstName} {a.LastName}".Trim();
                    if (!string.IsNullOrWhiteSpace(name)) srRecipientNames[(RecipientType.Agent, a.Id)] = name;
                }
            }
            var srHeadIds = rawSalesReturns.Where(r => r.RecipientType == RecipientType.Head && r.RecipientId > 0).Select(r => r.RecipientId).Distinct().ToList();
            if (srHeadIds.Any() && _salesPortalClient != null)
            {
                try
                {
                    using var srHeadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    srHeadCts.CancelAfter(TimeSpan.FromMilliseconds(2500));
                    var srHeadTasks = srHeadIds.Select(async id =>
                    {
                        try
                        {
                            var h = await _salesPortalClient.GetHeadByIdAsync(id, srHeadCts.Token);
                            var name = h != null ? $"{h.FirstName} {h.LastName}".Trim() : null;
                            return (id, name);
                        }
                        catch { return (id, (string?)null); }
                    });
                    foreach (var (id, name) in await Task.WhenAll(srHeadTasks))
                    {
                        if (!string.IsNullOrWhiteSpace(name)) srRecipientNames[(RecipientType.Head, id)] = name!;
                    }
                }
                catch { }
            }

            var salesReturns = rawSalesReturns.Select(r => new SalesReturnResponse(
                r.Id,
                r.DocumentNumber,
                r.RecipientType.ToString(),
                r.RecipientId,
                r.OriginalSaleReference,
                r.ExternalReference,
                r.Amount,
                r.Currency,
                r.Reason,
                r.Status.ToString(),
                r.RequestedByUserId,
                null,
                r.RequestedAt,
                r.ApprovedByUserId,
                r.ApprovedAt,
                r.RejectedByUserId,
                r.RejectedAt,
                r.RejectionReason,
                r.CorrelationId,
                r.CreatedAt,
                r.UpdatedAt,
                r.RowVersion != null ? Convert.ToBase64String(r.RowVersion) : null,
                srRecipientNames.TryGetValue((r.RecipientType, r.RecipientId), out var srRecName) ? srRecName : null
            )).ToList();

            var purchaseReturns = rawPurchaseReturns.Select(r => new PurchaseReturnResponse(
                r.Id,
                r.DocumentNumber,
                r.SupplierId,
                r.OriginalPurchaseReference,
                r.ExternalReference,
                r.Amount,
                r.Currency,
                r.Reason,
                r.Status.ToString(),
                r.RequestedByUserId,
                null,
                r.RequestedAt,
                r.ApprovedByUserId,
                r.ApprovedAt,
                r.RejectedByUserId,
                r.RejectedAt,
                r.RejectionReason,
                r.CorrelationId,
                r.CreatedAt,
                r.UpdatedAt,
                r.RowVersion != null ? Convert.ToBase64String(r.RowVersion) : null
            )).ToList();

            // 4. Gather source records IDs to fetch related GL and Journal entries
            var sources = new List<(string Type, string Id)>();
            foreach (var tid in txIds)
            {
                sources.Add(("FinancialTransaction", tid.ToString()));
            }
            foreach (var sp in supplierPayments)
            {
                sources.Add(("SupplierPayment", sp.Id.ToString()));
            }
            foreach (var sr in salesReturns)
            {
                sources.Add(("SalesReturn", sr.Id.ToString()));
            }
            foreach (var pr in purchaseReturns)
            {
                sources.Add(("PurchaseReturn", pr.Id.ToString()));
            }

            var ledgerEntries = new List<GeneralLedgerEntryDto>();
            var journalEntries = new List<GlJournalEntryResponse>();

            if (sources.Count > 0)
            {
                var sourceIds = sources.Select(s => s.Id).ToList();
                var sourceTypes = sources.Select(s => s.Type).ToList();

                using var dbCtx6 = _dbContextFactory.CreateDbContext();
                using var dbCtx7 = _dbContextFactory.CreateDbContext();
                using var dbCtx8 = _dbContextFactory.CreateDbContext();

                // Phase 2: Parallel GL, Journal, and COA queries
                var dbLedgerEntriesTask = dbCtx6.GeneralLedgerEntries
                    .AsNoTracking()
                    .Where(g => sourceIds.Contains(g.SourceId) && sourceTypes.Contains(g.SourceType))
                    .ToListAsync(ct);

                var dbJournalEntriesTask = dbCtx7.JournalEntries
                    .AsNoTracking()
                    .Where(j => sourceIds.Contains(j.SourceId) && sourceTypes.Contains(j.SourceType))
                    .ToListAsync(ct);

                var coaMapTask = dbCtx8.ChartOfAccounts
                    .AsNoTracking()
                    .ToDictionaryAsync(c => c.Id, ct);

                await Task.WhenAll(dbLedgerEntriesTask, dbJournalEntriesTask, coaMapTask);

                var matchedLedgerEntries = dbLedgerEntriesTask.Result
                    .Where(g => sources.Any(s => s.Type == g.SourceType && s.Id == g.SourceId))
                    .ToList();

                var coaMap = coaMapTask.Result;

                ledgerEntries = matchedLedgerEntries
                    .Select(g => new GeneralLedgerEntryDto(
                        g.Id,
                        g.AccountId,
                        coaMap.TryGetValue(g.AccountId, out var coa) ? coa.Name : "Unknown",
                        coaMap.TryGetValue(g.AccountId, out var coa2) ? coa2.Code : "Unknown",
                        g.Debit,
                        g.Credit,
                        g.Description,
                        g.PostingDate
                    ))
                    .OrderBy(g => g.PostingDate)
                    .ToList();

                var matchedJournals = dbJournalEntriesTask.Result
                    .Where(j => sources.Any(s => s.Type == j.SourceType && s.Id == j.SourceId))
                    .ToList();

                if (matchedJournals.Count > 0)
                {
                    var journalIds = matchedJournals.Select(j => j.Id).ToList();
                    
                    using var dbCtx9 = _dbContextFactory.CreateDbContext();
                    var dbLines = await dbCtx9.JournalEntryLines
                        .AsNoTracking()
                        .Where(l => journalIds.Contains(l.JournalEntryId))
                        .ToListAsync(ct);

                    journalEntries = matchedJournals.Select(j => new GlJournalEntryResponse(
                        j.Id,
                        j.JournalNumber,
                        j.EntryDate,
                        j.PostingDate,
                        j.Description,
                        j.Reference,
                        j.SourceType,
                        j.SourceId,
                        j.Status.ToString().ToLower(),
                        j.ReversalOfJournalEntryId,
                        j.ReversedByJournalEntryId,
                        j.CorrelationId,
                        j.CreatedBy,
                        j.ApprovedBy,
                        j.ApprovedAt,
                        j.RejectedBy,
                        j.RejectedAt,
                        j.RejectionReason,
                        j.PostedBy,
                        j.CreatedAt,
                        j.UpdatedAt,
                        dbLines
                            .Where(l => l.JournalEntryId == j.Id)
                            .Select(l => new GlJournalEntryLineResponse(
                                l.Id,
                                l.AccountId,
                                l.LineNumber,
                                l.LineDescription,
                                l.Debit,
                                l.Credit,
                                l.SourceReference,
                                l.CreatedAt
                            ))
                            .ToList()
                    )).ToList();
                }
            }

            return new SalesEntryDetailResponse<TDetail>(
                salesDetail,
                supplierPayments,
                salesReturns,
                purchaseReturns,
                ledgerEntries,
                journalEntries,
                outboxMessages
            );
        }

        public async Task<IEnumerable<SalesmanResponse>> GetSalesmenAsync(CancellationToken ct)
        {
            return await _salesPortalClient.GetSalesmenAsync(ct);
        }

        public Task<PagedResponse<OpenDealEntryResponse>> GetOpenDealsAsync(int page, int pageSize, string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
            => GetOpenDealsAsync(page, pageSize, serviceType, search, salesmanId, paymentStatus, startDate, endDate, dealStatus: null, ct);

        public async Task<PagedResponse<OpenDealEntryResponse>> GetOpenDealsAsync(int page, int pageSize, string? serviceType, string? search, long? salesmanId, string? paymentStatus, DateTime? startDate, DateTime? endDate, string? dealStatus, CancellationToken ct = default)
        {
            var paged = await _salesPortalClient.GetOpenDealsAsync(page, pageSize, serviceType, search, salesmanId, paymentStatus, startDate, endDate, dealStatus, ct);
            if (paged?.Items != null && paged.Items.Count > 0)
            {
                var missingVisaCountry = paged.Items
                    .Where(x => string.Equals(x.ServiceType, "Visa", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(x.Country))
                    .ToList();

                if (missingVisaCountry.Count > 0)
                {
                    var enrichTasks = missingVisaCountry.Select(async item =>
                    {
                        try
                        {
                            var detail = await _salesPortalClient.GetVisaApplicationByIdAsync(item.Id, ct);
                            if (detail != null && !string.IsNullOrWhiteSpace(detail.CountryName ?? detail.Country))
                            {
                                var c = detail.CountryName ?? detail.Country;
                                item.Country = c;
                                item.CountryName = c;
                            }
                        }
                        catch { }
                    });
                    await Task.WhenAll(enrichTasks);
                }
            }
            return paged ?? PagedResponse<OpenDealEntryResponse>.Create(new List<OpenDealEntryResponse>(), 0, page, pageSize);
        }

        public Task<OpenDealsSummaryResponse> GetOpenDealsSummaryAsync(string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
            => GetOpenDealsSummaryAsync(serviceType, search, salesmanId, paymentStatus, startDate, endDate, dealStatus: null, ct);

        public async Task<OpenDealsSummaryResponse> GetOpenDealsSummaryAsync(string? serviceType, string? search, long? salesmanId, string? paymentStatus, DateTime? startDate, DateTime? endDate, string? dealStatus, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetOpenDealsSummaryAsync(serviceType, search, salesmanId, paymentStatus, startDate, endDate, dealStatus, ct);
        }

                public async Task<IEnumerable<SalesmanServiceEntryResponse>> GetSalesmanServiceEntriesAsync(long salesmanId, string? salesmanName = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetSalesmanServiceEntriesAsync(salesmanId, salesmanName, startDate, endDate, ct);
        }

        public async Task<IEnumerable<SalesmanReportResponse>> GetSalesmenReportAsync(DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            var reports = (await _salesPortalClient.GetSalesmenReportAsync(startDate, endDate, ct))?.ToList() ?? new List<SalesmanReportResponse>();
            return reports;
        }

        public async Task<IEnumerable<SalesmanProfitRecordResponse>> GetSalesmanProfitRecordsAsync(long salesmanId, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.GetSalesmanProfitRecordsAsync(salesmanId, startDate, endDate, ct);
        }

        private static string NormalizeReferenceType(string serviceType)
        {
            return serviceType.ToLower() switch
            {
                "flight_booking" or "flights" => "flights",
                "hotel_booking" or "hotels" => "hotels",
                "holiday_package" or "holiday-packages" or "holiday" => "holiday-packages",
                "vfs_appointment" or "vfs-appointments" or "vfs" => "vfs",
                "transportation" or "transportations" or "transport" => "transportation",
                "other_service" or "other-services" or "other" => "other-services",
                "visa_application" or "visa" or "visas" => "visa",
                _ => serviceType.ToLower()
            };
        }

        public async Task UpdatePaymentStatusAsync(string serviceType, long id, string status, long approvedByUserId, long? cashAccountId, string? referenceId, CancellationToken ct)
        {
            var (paymentMethod, bankId, payableAmount, clientType, agentId, headId) = await GetBookingInfoAsync(serviceType, id, ct);

            var approvalRequest = new ProcessServicePaymentApprovalRequest(
                ServiceType: serviceType,
                BookingId: id,
                Status: status,
                ApprovedByUserId: approvedByUserId,
                ExplicitCashAccountId: cashAccountId,
                ExplicitReferenceId: referenceId,
                RawPaymentMethod: paymentMethod,
                RawBankId: bankId,
                PayableAmount: payableAmount,
                ClientType: clientType,
                AgentId: agentId,
                HeadId: headId
            );

            await _approvalWorkflow.ExecuteApprovalWorkflowAsync(approvalRequest, ct);

            await _salesPortalClient.UpdatePaymentStatusAsync(serviceType, id.ToString(), status, referenceId?.Trim(), ct);
        }

        public async Task UpdateBookingProcessingStatusAsync(string serviceType, long id, string status, long userId, bool isMasterAccountant, CancellationToken ct)
        {
            var cleanStatus = (status ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(cleanStatus))
            {
                throw new ArgumentException("Status cannot be empty.");
            }

            var (isClosed, processingStatus) = await GetBookingDealStateAsync(serviceType, id, ct);
            var normProc = (processingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace('_', ' ');

            // Never allow unlocking or reopening a Deal Cancelled booking
            var isClosingRequest = cleanStatus == "completed" || cleanStatus == "closed" || cleanStatus == "deal_closed" || cleanStatus == "locked"
                || cleanStatus == "deal cancelled" || cleanStatus == "deal_cancelled";
            if (!isClosingRequest && normProc == "deal cancelled")
            {
                throw new InvalidOperationException("Cannot unlock a deal-cancelled booking.");
            }

            // If attempting to unlock a closed deal, require master_accountant
            if (!isClosingRequest && !isMasterAccountant)
            {
                if (isClosed)
                {
                    throw new InvalidOperationException("Only Master Accountants have permission to unlock a closed deal.");
                }
            }

            string? targetProcessingStatus = null;
            if (isClosingRequest)
            {
                targetProcessingStatus = await ResolveTargetProcessingStatusOnDealCloseAsync(serviceType, id, ct);
            }

            await _salesPortalClient.UpdateBookingProcessingStatusAsync(serviceType, id, cleanStatus, targetProcessingStatus, ct);
        }

        private async Task<string?> ResolveTargetProcessingStatusOnDealCloseAsync(string serviceType, long id, CancellationToken ct)
        {
            var normType = (serviceType ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_");
            switch (normType)
            {
                case "flight_booking":
                case "flights":
                case "flight":
                    return "success";

                case "hotel_booking":
                case "hotels":
                case "hotel":
                case "holiday_package":
                case "holiday_packages":
                case "holiday":
                case "holidays":
                case "vfs_appointment":
                case "vfs_appointments":
                case "vfs":
                case "transportation":
                case "transportations":
                case "transport":
                case "other_service":
                case "other_services":
                case "other":
                    return "completed";

                case "visa_application":
                case "visa":
                case "visas":
                {
                    var visa = await _salesPortalClient.GetVisaApplicationByIdAsync(id, ct);
                    if (visa == null)
                    {
                        return null;
                    }

                    bool handledByOperations = false;
                    if (_dbContextFactory != null)
                    {
                        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
                        VisaCountry? country = null;
                        if (visa.CountryId > 0)
                        {
                            country = await db.VisaCountries
                                .AsNoTracking()
                                .FirstOrDefaultAsync(c => c.Id == visa.CountryId, ct);
                        }

                        var rawName = (visa.CountryName ?? visa.Country)?.Trim();
                        if (country == null && !string.IsNullOrWhiteSpace(rawName))
                        {
                            var upperName = rawName.ToUpperInvariant();
                            country = await db.VisaCountries
                                .AsNoTracking()
                                .FirstOrDefaultAsync(c => c.Name.ToUpper() == upperName, ct);
                        }

                        if (country != null)
                        {
                            handledByOperations = country.HandledByOperations;
                        }
                        else if (!string.IsNullOrWhiteSpace(rawName))
                        {
                            handledByOperations = string.Equals(rawName, "BAHRAIN", StringComparison.OrdinalIgnoreCase);
                        }
                    }

                    return handledByOperations ? null : "approved";
                }

                default:
                    return null;
            }
        }

        public async Task UpdateBookingOperationClosedAsync(string serviceType, long id, bool operationClosed, long userId, bool isMasterAccountant, CancellationToken ct)
        {
            if (!operationClosed && !isMasterAccountant)
            {
                throw new InvalidOperationException("Only Master Accountants have permission to unlock an operationally closed booking.");
            }

            await _salesPortalClient.UpdateBookingOperationClosedAsync(serviceType, id, operationClosed, ct);
        }

        public async Task<string?> UploadVisaDocumentAsync(long id, System.IO.Stream fileStream, string fileName, string contentType, long currentUserId, CancellationToken ct = default)
        {
            var visa = await _salesPortalClient.GetVisaApplicationByIdAsync(id, ct);
            if (visa == null)
            {
                throw new InvalidOperationException($"Visa application #{id} was not found.");
            }
            if (visa.IsDealClosed)
            {
                throw new InvalidOperationException("Cannot upload visa document on a closed deal.");
            }
            var normStatus = (visa.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");
            if (normStatus != "approved")
            {
                throw new InvalidOperationException($"Visa document upload is only enabled when status is Approved (current: {visa.ProcessingStatus}).");
            }

            return await _salesPortalClient.UploadVisaDocumentAsync(id, fileStream, fileName, contentType, ct);
        }

        public async Task<FinalizeVisaRejectionResult> FinalizeVisaRejectionAsync(
            long id,
            System.IO.Stream? rejectionDocStream,
            string? rejectionDocFileName,
            string? rejectionDocContentType,
            string? note,
            string? refundNote,
            decimal rejectionFee,
            decimal? payableAmount,
            long currentUserId,
            CancellationToken ct = default)
        {
            if (rejectionFee < 0m)
                throw new InvalidOperationException("Rejection fee cannot be negative.");
            if (payableAmount.HasValue && payableAmount.Value < 0m)
                throw new InvalidOperationException("Payable sale amount cannot be negative.");

            var visa = await _salesPortalClient.GetVisaApplicationByIdAsync(id, ct);
            if (visa == null)
                throw new InvalidOperationException($"Visa application #{id} was not found.");
            if (visa.IsDealClosed)
                throw new InvalidOperationException("Cannot finalize rejection on a closed deal.");

            var normStatus = (visa.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");
            if (normStatus != "reject pending" && normStatus != "operator work complete")
                throw new InvalidOperationException($"Visa rejection can only be finalized while status is Reject Pending (current: {visa.ProcessingStatus}).");

            var effectiveNote = !string.IsNullOrWhiteSpace(note) ? note.Trim() : visa.RejectionNote;
            return await _salesPortalClient.FinalizeVisaRejectionAsync(
                id,
                rejectionDocStream,
                rejectionDocFileName,
                rejectionDocContentType,
                effectiveNote,
                refundNote,
                rejectionFee,
                payableAmount,
                currentUserId,
                ct);
        }

        public async Task<OperatorCompleteVisaWorkResult> CompleteOperatorVisaWorkAsync(
            long id,
            long currentUserId,
            CancellationToken ct = default)
        {
            var visa = await _salesPortalClient.GetVisaApplicationByIdAsync(id, ct);
            if (visa == null)
            {
                throw new InvalidOperationException($"Visa application #{id} was not found.");
            }
            if (visa.OperationClosed)
            {
                throw new InvalidOperationException("Cannot complete operator work on an operationally closed visa.");
            }

            var normStatus = (visa.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");
            if (normStatus == "operator work complete")
            {
                throw new InvalidOperationException("Operator work is already marked complete for this visa application.");
            }
            if (normStatus is not ("under review" or "processing"))
            {
                throw new InvalidOperationException($"Operator work can only be completed while status is under review or processing (current: {visa.ProcessingStatus}).");
            }

            if (_dbContextFactory != null)
            {
                await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
                var extRef = id.ToString();
                var hasApprovedSupplierPayment = await db.SupplierPayments
                    .AsNoTracking()
                    .AnyAsync(p => p.Status == FinancialTransactionStatus.Approved &&
                                   p.ExternalReference == extRef &&
                                   (p.ServiceType == "Visa" || p.ServiceType == "visa" || p.ServiceType == "visa_application"), ct);
                if (!hasApprovedSupplierPayment)
                {
                    throw new InvalidOperationException("Approve the first supplier payment before marking Operator Work Complete.");
                }
            }

            return await _salesPortalClient.CompleteOperatorVisaWorkAsync(id, currentUserId, ct);
        }

        private async Task<(bool IsDealClosed, string? ProcessingStatus)> GetBookingDealStateAsync(string serviceType, long id, CancellationToken ct)
        {
            try
            {
                switch (serviceType.ToLower())
                {
                    case "flight_booking":
                    case "flights":
                    case "flight":
                    {
                        var b = await _salesPortalClient.GetFlightBookingByIdAsync(id, ct);
                        return b == null ? (false, null) : (b.IsDealClosed, b.ProcessingStatus);
                    }
                    case "hotel_booking":
                    case "hotels":
                    case "hotel":
                    {
                        var b = await _salesPortalClient.GetHotelBookingByIdAsync(id, ct);
                        return b == null ? (false, null) : (b.IsDealClosed, b.ProcessingStatus);
                    }
                    case "holiday_package":
                    case "holiday-packages":
                    case "holiday":
                    case "holidays":
                    {
                        var b = await _salesPortalClient.GetHolidayPackageByIdAsync(id, ct);
                        return b == null ? (false, null) : (b.IsDealClosed, b.ProcessingStatus);
                    }
                    case "vfs_appointment":
                    case "vfs-appointments":
                    case "vfs":
                    {
                        var b = await _salesPortalClient.GetVfsAppointmentByIdAsync(id, ct);
                        return b == null ? (false, null) : (b.IsDealClosed, b.ProcessingStatus);
                    }
                    case "transportation":
                    case "transportations":
                    case "transport":
                    {
                        var b = await _salesPortalClient.GetTransportationByIdAsync(id, ct);
                        return b == null ? (false, null) : (b.IsDealClosed, b.ProcessingStatus);
                    }
                    case "other_service":
                    case "other-services":
                    case "other":
                    {
                        var b = await _salesPortalClient.GetOtherServiceByIdAsync(id, ct);
                        return b == null ? (false, null) : (b.IsDealClosed, b.ProcessingStatus);
                    }
                    case "visa_application":
                    case "visa":
                    case "visas":
                    {
                        var b = await _salesPortalClient.GetVisaApplicationByIdAsync(id, ct);
                        return b == null ? (false, null) : (b.IsDealClosed, b.ProcessingStatus);
                    }
                    default:
                        return (false, null);
                }
            }
            catch
            {
                return (false, null);
            }
        }

        private static bool IsCashPayment(string? pm)
        {
            if (string.IsNullOrWhiteSpace(pm)) return false;
            var norm = pm.Trim().ToLowerInvariant();
            return norm.Contains("cash");
        }

        private static bool IsBankOrOnlinePayment(string? pm)
        {
            if (string.IsNullOrWhiteSpace(pm)) return false;
            var norm = pm.Trim().ToLowerInvariant();
            return norm.Contains("online") || norm.Contains("bank") || norm.Contains("transfer") || norm.Contains("card") || norm.Contains("cheque") || norm.Contains("deposit") || norm.Contains("upi");
        }

        private async Task<(string? paymentMethod, long? bankId, decimal payableAmount, string? clientType, long? agentId, long? headId)> GetBookingInfoAsync(
            string serviceType, long id, CancellationToken ct)
        {
            try
            {
                return serviceType.ToLower() switch
                {
                    "flight_booking" or "flights" => await GetFlightInfoAsync(id, ct),
                    "hotel_booking" or "hotels" => await GetHotelInfoAsync(id, ct),
                    "holiday_package" or "holiday-packages" or "holiday" => await GetHolidayInfoAsync(id, ct),
                    "vfs_appointment" or "vfs-appointments" or "vfs" => await GetVfsInfoAsync(id, ct),
                    "transportation" or "transportations" or "transport" => await GetTransportInfoAsync(id, ct),
                    "other_service" or "other-services" or "other" => await GetOtherServiceInfoAsync(id, ct),
                    "visa_application" or "visa" or "visas" => await GetVisaInfoAsync(id, ct),
                    _ => (null, null, 0m, null, null, null)
                };
            }
            catch
            {
                return (null, null, 0m, null, null, null);
            }
        }

        private async Task<(string?, long?, decimal, string?, long?, long?)> GetFlightInfoAsync(long id, CancellationToken ct)
        {
            var detail = await _salesPortalClient.GetFlightBookingByIdAsync(id, ct);
            return detail == null ? (null, null, 0m, null, null, null) : (detail.PaymentMethod, detail.BankId, detail.PayableAmount, detail.ClientType, detail.AgentId, detail.HeadId);
        }

        private async Task<(string?, long?, decimal, string?, long?, long?)> GetHotelInfoAsync(long id, CancellationToken ct)
        {
            var detail = await _salesPortalClient.GetHotelBookingByIdAsync(id, ct);
            return detail == null ? (null, null, 0m, null, null, null) : (detail.PaymentMethod, detail.BankId, detail.PayableAmount, detail.ClientType, detail.AgentId, detail.HeadId);
        }

        private async Task<(string?, long?, decimal, string?, long?, long?)> GetHolidayInfoAsync(long id, CancellationToken ct)
        {
            var detail = await _salesPortalClient.GetHolidayPackageByIdAsync(id, ct);
            return detail == null ? (null, null, 0m, null, null, null) : (detail.PaymentMode, detail.BankId, detail.PayableAmount, detail.ClientType, detail.AgentId, detail.HeadId);
        }

        private async Task<(string?, long?, decimal, string?, long?, long?)> GetVfsInfoAsync(long id, CancellationToken ct)
        {
            var detail = await _salesPortalClient.GetVfsAppointmentByIdAsync(id, ct);
            return detail == null ? (null, null, 0m, null, null, null) : (detail.PaymentMode, detail.BankId, detail.PayableAmount, detail.ClientType, detail.AgentId, detail.HeadId);
        }

        private async Task<(string?, long?, decimal, string?, long?, long?)> GetTransportInfoAsync(long id, CancellationToken ct)
        {
            var detail = await _salesPortalClient.GetTransportationByIdAsync(id, ct);
            return detail == null ? (null, null, 0m, null, null, null) : (detail.PaymentMethod, detail.BankId, detail.PayableAmount, detail.ClientType, detail.AgentId, detail.HeadId);
        }

        private async Task<(string?, long?, decimal, string?, long?, long?)> GetOtherServiceInfoAsync(long id, CancellationToken ct)
        {
            var detail = await _salesPortalClient.GetOtherServiceByIdAsync(id, ct);
            return detail == null ? (null, null, 0m, null, null, null) : (detail.PaymentMethod, detail.BankId, detail.PayableAmount, detail.ClientType, detail.AgentId, detail.HeadId);
        }

        private async Task<(string?, long?, decimal, string?, long?, long?)> GetVisaInfoAsync(long id, CancellationToken ct)
        {
            var detail = await _salesPortalClient.GetVisaApplicationByIdAsync(id, ct);
            if (detail == null) return (null, null, 0m, null, null, null);
            var firstApplicant = detail.Applicants?.FirstOrDefault();
            var pm = firstApplicant?.PaymentMethod;
            var bId = firstApplicant?.BankId;
            return (pm, bId, detail.PayableAmount, detail.ClientType, detail.AgentId, detail.HeadId);
        }

        private static string BuildDefaultAccountantReceiptNarration(bool isBank, string? partyName, string? referenceId)
        {
            var upperParty = string.IsNullOrWhiteSpace(partyName) ? "CLIENT" : partyName.Trim().ToUpperInvariant();
            if (!isBank)
            {
                return $"BEING CASH RECEIVED {upperParty}";
            }

            return !string.IsNullOrWhiteSpace(referenceId)
                ? $"BEING PAYMENT RECEIVED {upperParty} REF:{referenceId.Trim()}"
                : $"BEING PAYMENT RECEIVED {upperParty}";
        }

        public async Task UpdateReceiptPaymentStatusAsync(long receiptId, string status, long approvedByUserId, long? cashAccountId, string? referenceId, CancellationToken ct)
            => await UpdateReceiptPaymentStatusAsync(receiptId, status, approvedByUserId, cashAccountId, null, referenceId, null, null, ct);

        public async Task UpdateReceiptPaymentStatusAsync(
            long receiptId,
            string status,
            long approvedByUserId,
            long? cashAccountId,
            long? bankId,
            string? referenceId,
            string? reason = null,
            string? accountantNarration = null,
            CancellationToken ct = default)
        {
            var refIdStr = receiptId.ToString();
            var cleanRef = !string.IsNullOrWhiteSpace(referenceId) ? referenceId.Trim() : null;
            var isApprove = string.Equals(status, "success", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "approved", StringComparison.OrdinalIgnoreCase);
            var isReject = string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "rejected", StringComparison.OrdinalIgnoreCase);

            if (cashAccountId.HasValue && bankId.HasValue)
            {
                throw new InvalidOperationException("Select either a Cash Account or a Bank Account, not both.");
            }

            string? syncBankName = null;
            long? syncBankId = null;

            using (var dbContext = await _dbContextFactory.CreateDbContextAsync(ct))
            {
                var rawTxns = await dbContext.Transactions
                    .Where(t => t.ReferenceId == refIdStr || (cleanRef != null && t.ReferenceId == cleanRef))
                    .ToListAsync(ct);

                var existingTxns = rawTxns.Where(t =>
                    t.ReferenceType == TransactionReferenceType.Sale ||
                    (t.ReferenceType.HasValue && t.ReferenceType.Value.ToString().ToLower() == "receipt")
                ).ToList();

                var pendingTxn = existingTxns.FirstOrDefault(t => t.Status == FinancialTransactionStatus.Pending);
                var approvedTxn = existingTxns.FirstOrDefault(t => t.Status == FinancialTransactionStatus.Approved);

                var receipt = await _salesPortalClient.GetReceiptByIdAsync(receiptId, ct);
                var payMode = receipt?.PaymentMode ?? pendingTxn?.PaymentMethod.ToString() ?? "";

                long? resolvedCashId = null;
                long? resolvedBankId = null;

                if (isApprove)
                {
                    if (cashAccountId.HasValue)
                    {
                        var cashAcc = await dbContext.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == cashAccountId.Value && a.IsActive, ct);
                        if (cashAcc == null)
                            throw new KeyNotFoundException("Selected Cash Account was not found or is inactive.");
                        resolvedCashId = cashAcc.Id;
                        syncBankName = cashAcc.Name;
                    }
                    else if (bankId.HasValue)
                    {
                        var bank = await dbContext.Banks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bankId.Value && b.IsActive, ct);
                        if (bank == null)
                            throw new KeyNotFoundException("Selected Bank Account was not found or is inactive.");
                        resolvedBankId = bank.Id;
                        syncBankName = bank.BankName;
                        syncBankId = bank.Id;
                    }
                    else if (receipt?.BankId.HasValue == true)
                    {
                        var bank = await dbContext.Banks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == receipt.BankId.Value && b.IsActive, ct);
                        if (bank == null)
                            throw new KeyNotFoundException("Receipt bank account was not found or is inactive.");
                        resolvedBankId = bank.Id;
                        syncBankName = bank.BankName;
                        syncBankId = bank.Id;
                    }
                    else
                    {
                        throw new InvalidOperationException("Please select a destination Cash Account or Receiving Bank before approving.");
                    }
                }

                var isBankDestination = resolvedBankId.HasValue || (!resolvedCashId.HasValue && IsBankOrOnlinePayment(payMode));
                if (isBankDestination && !string.IsNullOrWhiteSpace(cleanRef) && !string.Equals(cleanRef, refIdStr, StringComparison.OrdinalIgnoreCase) && isApprove)
                {
                    var duplicateExists = await dbContext.Transactions.AnyAsync(t =>
                        t.ReferenceId != null &&
                        t.ReferenceId.ToLower() == cleanRef.ToLower() &&
                        t.ReferenceId != refIdStr &&
                        (pendingTxn == null || t.Id != pendingTxn.Id) &&
                        t.Status != FinancialTransactionStatus.Rejected, ct);

                    if (duplicateExists)
                    {
                        throw new InvalidOperationException($"Transaction Reference ID '{cleanRef}' has already been used for another application/payment and cannot be reused.");
                    }
                }

                if (isApprove)
                {
                    var isBank = resolvedBankId.HasValue;
                    string? resolvedPartyName = receipt?.HeadName;
                    if (string.IsNullOrWhiteSpace(resolvedPartyName) && receipt?.AgentId.HasValue == true)
                    {
                        var agent = await dbContext.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == receipt.AgentId.Value, ct);
                        resolvedPartyName = agent?.GetFullName() ?? receipt.AgentName;
                    }
                    else if (string.IsNullOrWhiteSpace(resolvedPartyName))
                    {
                        resolvedPartyName = receipt?.AgentName;
                    }

                    var resolvedNarration = !string.IsNullOrWhiteSpace(accountantNarration)
                        ? accountantNarration.Trim()
                        : BuildDefaultAccountantReceiptNarration(isBank, resolvedPartyName, cleanRef);

                    if (pendingTxn != null)
                    {
                        pendingTxn.SetDestinationAccount(resolvedCashId, resolvedBankId);
                        if (!string.IsNullOrWhiteSpace(cleanRef))
                        {
                            pendingTxn.SetReferenceId(cleanRef);
                        }
                        pendingTxn.SetDescription(resolvedNarration);
                        await dbContext.SaveChangesAsync(ct);
                        await _postingService.ApproveTransactionAsync(pendingTxn.Id, approvedByUserId, ct);
                    }
                    else if (approvedTxn == null && receipt != null)
                    {
                        var idempotencyKey = $"receipt-approval-{receiptId}";
                        var refType = string.Equals(receipt.Service, "wallet_deposit", StringComparison.OrdinalIgnoreCase)
                            ? "wallet_deposit"
                            : "receipt";

                        var transactionRequest = new CreateIncomingTransactionRequest(
                            DestinationAccountId: resolvedCashId,
                            DestinationBankId: resolvedBankId,
                            Amount: receipt.Amount,
                            PaymentMethod: isBank ? "bank" : "cash",
                            ReferenceType: refType,
                            ReferenceId: !string.IsNullOrWhiteSpace(cleanRef) ? cleanRef : receiptId.ToString(),
                            Description: resolvedNarration,
                            RecipientType: receipt.AgentId.HasValue ? "Agent" : "Head",
                            RecipientId: receipt.AgentId ?? receipt.HeadId
                        );
                        await _postingService.PostIncomingTransactionAsync(transactionRequest, approvedByUserId, idempotencyKey, ReceiptOrigin.ClientWallet, ct);
                    }
                }
                else if (isReject)
                {
                    if (pendingTxn != null)
                    {
                        await _postingService.RejectTransactionAsync(pendingTxn.Id, approvedByUserId, string.IsNullOrWhiteSpace(reason) ? "Receipt payment rejected" : reason.Trim(), ct);
                    }
                }
            }

            await _salesPortalClient.UpdateReceiptStatusDirectAsync(receiptId, isApprove ? "success" : status, cleanRef, syncBankName, syncBankId, ct);

            await _receiptNotificationService.PublishReceiptChangedAsync(
                referenceType: ReferenceTypes.Receipt,
                referenceId: receiptId.ToString(),
                includeApprovalQueue: true,
                includeGlobalList: true,
                cancellationToken: ct);
        }

        public async Task<ReceiptDetailResponse> CreateReceiptAsync(CreateAccountsReceiptRequest request, long currentUserId, CancellationToken ct = default)
        {
            if (request.Amount <= 0)
                throw new ArgumentException("Amount must be greater than zero.");

            if (string.IsNullOrWhiteSpace(request.ReferenceId))
                throw new ArgumentException("Reference ID is required.");

            var cleanRef = request.ReferenceId.Trim();

            var isBank = string.Equals(request.DestinationType, "bank", StringComparison.OrdinalIgnoreCase) || request.DestinationBankId.HasValue;
            var clientType = (request.ClientType ?? "general").Trim().ToLowerInvariant();

            using var db = _dbContextFactory.CreateDbContext();

            // Enforce Unique Reference ID in non-rejected Accounts Receipts & Transactions
            var exists = await db.AccountsReceipts.AnyAsync(r =>
                r.ReferenceId == cleanRef &&
                (r.Status == null || r.Status.ToLower() != "rejected"), ct);
            if (exists)
                throw new InvalidOperationException($"Reference ID '{cleanRef}' already exists. Reference ID must be unique.");

            var duplicateTxnExists = await db.Transactions.AnyAsync(t =>
                t.ReferenceId != null &&
                t.ReferenceId.ToLower() == cleanRef.ToLower() &&
                t.Status != FinancialTransactionStatus.Rejected, ct);
            if (duplicateTxnExists)
                throw new InvalidOperationException($"Transaction Reference ID '{cleanRef}' has already been used and cannot be reused.");

            string? bankName = null;
            string? cashAccountName = null;
            if (isBank)
            {
                if (!request.DestinationBankId.HasValue)
                {
                    var defaultBank = await db.Banks.FirstOrDefaultAsync(b => b.IsActive, ct);
                    if (defaultBank == null) throw new InvalidOperationException("No active Bank Account found.");
                    request = request with { DestinationBankId = defaultBank.Id };
                }
                var bank = await db.Banks.FindAsync(new object[] { request.DestinationBankId.Value }, ct);
                if (bank == null) throw new KeyNotFoundException("Destination bank account not found.");
                bankName = bank.BankName;
            }
            else
            {
                if (!request.DestinationAccountId.HasValue)
                {
                    var defaultCash = await db.Accounts.FirstOrDefaultAsync(a => a.Type == Domain.Enums.AccountType.Cash && a.IsActive, ct);
                    if (defaultCash == null) throw new InvalidOperationException("No active Cash Account found.");
                    request = request with { DestinationAccountId = defaultCash.Id };
                }
                var cashAcc = await db.Accounts.FindAsync(new object[] { request.DestinationAccountId.Value }, ct);
                if (cashAcc == null) throw new KeyNotFoundException("Destination cash account not found.");
                cashAccountName = cashAcc.Name;
            }

            var receiptDocNo = $"TXS-ARCPT-{DateTime.UtcNow:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}";
            AccountsReceipt accountsReceipt;

            if (clientType == "agent")
            {
                if (!request.AgentId.HasValue)
                    throw new ArgumentException("Agent ID is required for agent receipts.");

                var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == request.AgentId.Value, ct);
                if (agent == null)
                    throw new KeyNotFoundException($"Agent with ID {request.AgentId.Value} was not found.");

                var clientName = !string.IsNullOrWhiteSpace(request.ClientName)
                    ? request.ClientName.Trim()
                    : agent.GetFullName();

                accountsReceipt = new AccountsReceipt
                {
                    ReceiptNumber = receiptDocNo,
                    ReferenceId = cleanRef,
                    DestinationType = isBank ? "bank" : "account",
                    DestinationAccountId = isBank ? null : request.DestinationAccountId,
                    DestinationBankId = isBank ? request.DestinationBankId : null,
                    Amount = request.Amount,
                    Narration = request.Description?.Trim(),
                    PaymentProof = request.PaymentProof,
                    CreatedByUserId = currentUserId,
                    CreatedAt = DateTime.UtcNow,
                    ReceiptDate = request.ReceiptDate ?? DateTime.UtcNow,
                    SalesmanId = request.SalesmanId ?? agent.SalesmanId,
                    SalesmanName = request.SalesmanName,
                    ClientType = "agent",
                    AgentId = agent.Id,
                    ClientName = clientName,
                    Status = "pending",
                    SyncStatus = "Synced",
                    ReceiptCategory = ReceiptCategory.ClientWallet
                };
            }
            else if (clientType == "customer")
            {
                if (!request.SalesmanId.HasValue || !request.HeadId.HasValue)
                    throw new ArgumentException("SalesmanId and HeadId are required for customer receipts.");

                var clientName = !string.IsNullOrWhiteSpace(request.ClientName) ? request.ClientName.Trim() : "Customer Head";

                if ((string.IsNullOrWhiteSpace(clientName) || clientName.Equals("Customer Head", StringComparison.OrdinalIgnoreCase)) && _salesPortalClient != null)
                {
                    try
                    {
                        var head = await _salesPortalClient.GetHeadByIdAsync(request.HeadId.Value, ct);
                        if (head != null)
                        {
                            var resolvedName = $"{head.FirstName} {head.LastName}".Trim();
                            if (!string.IsNullOrWhiteSpace(resolvedName))
                            {
                                clientName = resolvedName;
                            }
                        }
                    }
                    catch { }
                }

                accountsReceipt = new AccountsReceipt
                {
                    ReceiptNumber = receiptDocNo,
                    ReferenceId = cleanRef,
                    DestinationType = isBank ? "bank" : "account",
                    DestinationAccountId = isBank ? null : request.DestinationAccountId,
                    DestinationBankId = isBank ? request.DestinationBankId : null,
                    Amount = request.Amount,
                    Narration = request.Description?.Trim(),
                    PaymentProof = request.PaymentProof,
                    CreatedByUserId = currentUserId,
                    CreatedAt = DateTime.UtcNow,
                    ReceiptDate = request.ReceiptDate ?? DateTime.UtcNow,
                    SalesmanId = request.SalesmanId.Value,
                    SalesmanName = request.SalesmanName,
                    ClientType = "customer",
                    HeadId = request.HeadId.Value,
                    ClientName = clientName,
                    Status = "pending",
                    SyncStatus = "PendingApproval",
                    ReceiptCategory = ReceiptCategory.ClientWallet
                };
            }
            else
            {
                accountsReceipt = new AccountsReceipt
                {
                    ReceiptNumber = receiptDocNo,
                    ReferenceId = cleanRef,
                    DestinationType = isBank ? "bank" : "account",
                    DestinationAccountId = isBank ? null : request.DestinationAccountId,
                    DestinationBankId = isBank ? request.DestinationBankId : null,
                    Amount = request.Amount,
                    Narration = request.Description?.Trim(),
                    PaymentProof = request.PaymentProof,
                    CreatedByUserId = currentUserId,
                    CreatedAt = DateTime.UtcNow,
                    ReceiptDate = request.ReceiptDate ?? DateTime.UtcNow,
                    Status = "pending",
                    SyncStatus = "Synced",
                    ClientType = "general",
                    ReceiptCategory = ReceiptCategory.General
                };
            }

            db.AccountsReceipts.Add(accountsReceipt);
            await db.SaveChangesAsync(ct);

            // Receipts created by accountants auto-post immediately to the selected Cash/Bank account and client wallet.
            string? clientNarrationOverride = null;
            if (clientType == "agent" || clientType == "customer")
            {
                clientNarrationOverride = !string.IsNullOrWhiteSpace(accountsReceipt.Narration)
                    ? accountsReceipt.Narration.Trim()
                    : BuildDefaultAccountantReceiptNarration(isBank, accountsReceipt.ClientName, cleanRef);
            }

            await PostApprovedAccountsReceiptAsync(db, accountsReceipt, bankName, cashAccountName, currentUserId, "Accounts Receipt Auto-Approved", ct, clientNarrationOverride);

            await _receiptNotificationService.PublishReceiptChangedAsync(
                referenceType: ReferenceTypes.Receipt,
                referenceId: accountsReceipt.Id.ToString(),
                includeApprovalQueue: true,
                includeGlobalList: true,
                cancellationToken: ct);

            return MapAccountsReceiptToDetailResponse(accountsReceipt, bankName, cashAccountName);
        }

        private async Task PostApprovedAccountsReceiptAsync(
            AccountsDbContext db,
            AccountsReceipt receipt,
            string? resolvedBankName,
            string? resolvedCashName,
            long actorUserId,
            string auditAction,
            CancellationToken ct,
            string? accountantNarrationOverride = null)
        {
            var isBank = string.Equals(receipt.DestinationType, "bank", StringComparison.OrdinalIgnoreCase);
            var cleanRef = receipt.ReferenceId;
            var clientType = (receipt.ClientType ?? "general").Trim().ToLowerInvariant();

            if (clientType == "agent")
            {
                if (!receipt.AgentId.HasValue)
                    throw new InvalidOperationException("Agent ID is missing on this receipt.");

                var clientName = !string.IsNullOrWhiteSpace(receipt.ClientName) ? receipt.ClientName.Trim() : "Agent";
                var agentSalesmanSuffix = !string.IsNullOrWhiteSpace(receipt.SalesmanName) ? $" (Salesman:{receipt.SalesmanName.Trim()})" : "";
                var agentEnding = clientName.EndsWith('.') ? "" : ".";
                var agentBaseDesc = $"Agent receipt [{receipt.ReceiptNumber}] for {clientName}{agentEnding}{agentSalesmanSuffix}";
                if (!string.IsNullOrWhiteSpace(receipt.Narration) && !receipt.Narration.StartsWith("Payment Receipt from", StringComparison.OrdinalIgnoreCase) && !receipt.Narration.Equals("Payment Collection", StringComparison.OrdinalIgnoreCase))
                {
                    agentBaseDesc += $" {receipt.Narration.Trim()}";
                }

                var agentFinalDesc = !string.IsNullOrWhiteSpace(accountantNarrationOverride)
                    ? accountantNarrationOverride.Trim()
                    : agentBaseDesc;

                var idempotencyKey = $"accounts-receipt-agent-{receipt.Id}-approve";
                var transactionRequest = new CreateIncomingTransactionRequest(
                    DestinationAccountId: isBank ? null : receipt.DestinationAccountId,
                    DestinationBankId: isBank ? receipt.DestinationBankId : null,
                    Amount: receipt.Amount,
                    PaymentMethod: isBank ? "bank" : "cash",
                    ReferenceType: "accounts_receipt",
                    ReferenceId: cleanRef,
                    Description: agentFinalDesc,
                    RecipientType: "Agent",
                    RecipientId: receipt.AgentId.Value
                );

                await _postingService.PostIncomingTransactionAsync(transactionRequest, actorUserId, idempotencyKey, ReceiptOrigin.ClientWallet, ct);
                receipt.Status = "success";
                receipt.SyncStatus = "Synced";
                receipt.FailureReason = null;
            }
            else if (clientType == "customer")
            {
                if (!receipt.SalesmanId.HasValue || !receipt.HeadId.HasValue)
                    throw new InvalidOperationException("SalesmanId and HeadId are required for customer receipts.");

                var clientName = !string.IsNullOrWhiteSpace(receipt.ClientName) ? receipt.ClientName.Trim() : "Customer";

                if (string.IsNullOrWhiteSpace(receipt.SalesPortalReceiptId))
                {
                    var internalReq = new CreateInternalReceiptRequest(
                        SalesmanId: receipt.SalesmanId.Value,
                        HeadId: receipt.HeadId.Value,
                        Amount: receipt.Amount,
                        PaymentMode: isBank ? "online" : "cash",
                        DestinationAccountId: isBank ? null : receipt.DestinationAccountId,
                        DestinationBankId: isBank ? receipt.DestinationBankId : null,
                        DestinationName: isBank ? resolvedBankName : (resolvedCashName ?? "Cash Account"),
                        Notes: receipt.Narration,
                        PaymentProof: receipt.PaymentProof,
                        ExternalReference: $"ARCPT-{receipt.Id}",
                        ReceiptDate: receipt.ReceiptDate ?? receipt.CreatedAt
                    );

                    try
                    {
                        var spReceipt = await _salesPortalClient.CreateReceiptAsync(internalReq, ct);
                        if (spReceipt != null)
                        {
                            receipt.SalesPortalReceiptId = spReceipt.ReceiptId;
                            receipt.SalesPortalDocumentNumber = spReceipt.DocumentNumber;
                            receipt.PaymentProof = spReceipt.PaymentProof ?? receipt.PaymentProof;
                        }
                    }
                    catch (Exception ex)
                    {
                        receipt.SyncStatus = "Failed";
                        receipt.Status = "failed";
                        receipt.FailureReason = ex.Message;
                        await db.SaveChangesAsync(ct);
                        throw new InvalidOperationException($"Receipt recorded in Accounts Portal (ID: {receipt.Id}) but failed to sync to Sales Portal: {ex.Message}. You can retry syncing from the receipts list.");
                    }
                }

                var customerSalesmanSuffix = !string.IsNullOrWhiteSpace(receipt.SalesmanName) ? $" (Salesman:{receipt.SalesmanName.Trim()})" : "";
                var clientEnding = clientName.EndsWith('.') ? "" : ".";
                var customerBaseDesc = $"Customer receipt [{receipt.SalesPortalDocumentNumber ?? receipt.ReceiptNumber}] for {clientName}{clientEnding}{customerSalesmanSuffix}";
                if (!string.IsNullOrWhiteSpace(receipt.Narration) && !receipt.Narration.StartsWith("Payment Receipt from", StringComparison.OrdinalIgnoreCase) && !receipt.Narration.Equals("Payment Collection", StringComparison.OrdinalIgnoreCase))
                {
                    customerBaseDesc += $" {receipt.Narration.Trim()}";
                }

                var customerFinalDesc = !string.IsNullOrWhiteSpace(accountantNarrationOverride)
                    ? accountantNarrationOverride.Trim()
                    : customerBaseDesc;

                var idempotencyKey = $"accounts-receipt-customer-{receipt.Id}-approve";
                var transactionRequest = new CreateIncomingTransactionRequest(
                    DestinationAccountId: isBank ? null : receipt.DestinationAccountId,
                    DestinationBankId: isBank ? receipt.DestinationBankId : null,
                    Amount: receipt.Amount,
                    PaymentMethod: isBank ? "bank" : "cash",
                    ReferenceType: "receipt",
                    ReferenceId: cleanRef,
                    Description: customerFinalDesc,
                    RecipientType: "Head",
                    RecipientId: receipt.HeadId
                );

                await _postingService.PostIncomingTransactionAsync(transactionRequest, actorUserId, idempotencyKey, ReceiptOrigin.ClientWallet, ct);
                receipt.SyncStatus = "Synced";
                receipt.Status = "success";
                receipt.FailureReason = null;
            }
            else
            {
                var generalFinalDesc = !string.IsNullOrWhiteSpace(accountantNarrationOverride)
                    ? accountantNarrationOverride.Trim()
                    : $"Accounts receipt [{receipt.ReceiptNumber}] Reference: {cleanRef}. {(string.IsNullOrWhiteSpace(receipt.Narration) ? "Payment Collection" : receipt.Narration.Trim())}";

                var idempotencyKey = $"accounts-receipt-create-{receipt.Id}-approve";
                var transactionRequest = new CreateIncomingTransactionRequest(
                    DestinationAccountId: isBank ? null : receipt.DestinationAccountId,
                    DestinationBankId: isBank ? receipt.DestinationBankId : null,
                    Amount: receipt.Amount,
                    PaymentMethod: isBank ? "bank" : "cash",
                    ReferenceType: "receipt",
                    ReferenceId: cleanRef,
                    Description: generalFinalDesc,
                    RecipientType: null,
                    RecipientId: null
                );

                await _postingService.PostIncomingTransactionAsync(transactionRequest, actorUserId, idempotencyKey, ReceiptOrigin.General, ct);
                receipt.Status = "success";
                receipt.SyncStatus = "Synced";
                receipt.FailureReason = null;
            }

            db.AuditLogs.Add(new AuditLog
            {
                ActorUserId = actorUserId,
                Action = auditAction,
                EntityType = "AccountsReceipt",
                EntityId = receipt.Id.ToString(),
                NewState = System.Text.Json.JsonSerializer.Serialize(new
                {
                    receipt.Id,
                    receipt.ReceiptNumber,
                    receipt.ReferenceId,
                    receipt.DestinationType,
                    receipt.DestinationAccountId,
                    receipt.DestinationBankId,
                    receipt.Status
                }),
                CorrelationId = Guid.NewGuid().ToString()
            });

            await db.SaveChangesAsync(ct);
        }

        public async Task UpdateAccountsReceiptStatusAsync(
            long accountsReceiptId,
            string status,
            long reviewedByUserId,
            long? cashAccountId = null,
            long? bankId = null,
            string? referenceId = null,
            string? reason = null,
            string? accountantNarration = null,
            CancellationToken ct = default)
        {
            if (cashAccountId.HasValue && bankId.HasValue)
            {
                throw new InvalidOperationException("Select either a Cash Account or a Bank Account, not both.");
            }

            var isApprove = string.Equals(status, "success", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "approved", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "posted", StringComparison.OrdinalIgnoreCase);
            var isReject = string.Equals(status, "rejected", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase);

            if (!isApprove && !isReject)
            {
                throw new ArgumentException($"Unsupported status '{status}'. Expected 'success'/'approved' or 'rejected'.");
            }

            using var db = _dbContextFactory.CreateDbContext();
            var receipt = await db.AccountsReceipts
                .Include(r => r.DestinationAccount)
                .Include(r => r.DestinationBank)
                .FirstOrDefaultAsync(r => r.Id == accountsReceiptId, ct);

            if (receipt == null)
                throw new KeyNotFoundException($"Accounts receipt #{accountsReceiptId} was not found.");

            var currentStatus = (receipt.Status ?? "").Trim().ToLowerInvariant();
            if (currentStatus == "success" || currentStatus == "approved" || currentStatus == "posted")
                throw new InvalidOperationException("This receipt has already been approved.");
            if (currentStatus == "rejected")
                throw new InvalidOperationException("This receipt has already been rejected.");

            if (isReject)
            {
                var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Rejected by Master Accountant" : reason.Trim();
                receipt.Status = "rejected";
                if (string.Equals(receipt.ClientType, "customer", StringComparison.OrdinalIgnoreCase))
                {
                    receipt.SyncStatus = "Rejected";
                }
                receipt.FailureReason = cleanReason;

                db.AuditLogs.Add(new AuditLog
                {
                    ActorUserId = reviewedByUserId,
                    Action = "Accounts Receipt Rejected",
                    EntityType = "AccountsReceipt",
                    EntityId = receipt.Id.ToString(),
                    NewState = System.Text.Json.JsonSerializer.Serialize(new { receipt.Id, receipt.ReceiptNumber, receipt.Status, Reason = cleanReason }),
                    CorrelationId = Guid.NewGuid().ToString()
                });

                await db.SaveChangesAsync(ct);

                await _receiptNotificationService.PublishReceiptChangedAsync(
                    referenceType: ReferenceTypes.Receipt,
                    referenceId: receipt.Id.ToString(),
                    includeApprovalQueue: true,
                    includeGlobalList: true,
                    cancellationToken: ct);
                return;
            }

            // Approve path: resolve and validate destination Cash or Bank account
            string? resolvedBankName = null;
            string? resolvedCashName = null;
            if (cashAccountId.HasValue)
            {
                var cashAcc = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == cashAccountId.Value && a.IsActive, ct);
                if (cashAcc == null)
                    throw new KeyNotFoundException("Selected Cash Account was not found or is inactive.");
                receipt.DestinationType = "account";
                receipt.DestinationAccountId = cashAcc.Id;
                receipt.DestinationBankId = null;
                resolvedCashName = cashAcc.Name;
            }
            else if (bankId.HasValue)
            {
                var bank = await db.Banks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bankId.Value && b.IsActive, ct);
                if (bank == null)
                    throw new KeyNotFoundException("Selected Bank Account was not found or is inactive.");
                receipt.DestinationType = "bank";
                receipt.DestinationBankId = bank.Id;
                receipt.DestinationAccountId = null;
                resolvedBankName = bank.BankName;
            }
            else if (string.Equals(receipt.DestinationType, "bank", StringComparison.OrdinalIgnoreCase) && receipt.DestinationBankId.HasValue)
            {
                var bank = await db.Banks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == receipt.DestinationBankId.Value && b.IsActive, ct);
                if (bank == null)
                    throw new KeyNotFoundException("Destination bank account not found or inactive. Please select an active Bank or Cash Account.");
                resolvedBankName = bank.BankName;
            }
            else if (receipt.DestinationAccountId.HasValue)
            {
                var cashAcc = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == receipt.DestinationAccountId.Value && a.IsActive, ct);
                if (cashAcc == null)
                    throw new KeyNotFoundException("Destination cash account not found or inactive. Please select an active Cash or Bank Account.");
                receipt.DestinationType = "account";
                resolvedCashName = cashAcc.Name;
            }
            else
            {
                throw new InvalidOperationException("Please select a destination Cash Account or Bank Account before approving.");
            }

            if (!string.IsNullOrWhiteSpace(referenceId))
            {
                var updatedRef = referenceId.Trim();
                if (!string.Equals(updatedRef, receipt.ReferenceId, StringComparison.OrdinalIgnoreCase))
                {
                    var dupReceipt = await db.AccountsReceipts.AnyAsync(r =>
                        r.Id != receipt.Id &&
                        r.ReferenceId == updatedRef &&
                        (r.Status == null || r.Status.ToLower() != "rejected"), ct);
                    if (dupReceipt)
                        throw new InvalidOperationException($"Reference ID '{updatedRef}' already exists.");
                    receipt.ReferenceId = updatedRef;
                }
            }

            var effectiveNarration = !string.IsNullOrWhiteSpace(accountantNarration)
                ? accountantNarration.Trim()
                : BuildDefaultAccountantReceiptNarration(
                    string.Equals(receipt.DestinationType, "bank", StringComparison.OrdinalIgnoreCase),
                    receipt.ClientName,
                    receipt.ReferenceId);

            await PostApprovedAccountsReceiptAsync(db, receipt, resolvedBankName, resolvedCashName, reviewedByUserId, "Accounts Receipt Approved", ct, effectiveNarration);

            await _receiptNotificationService.PublishReceiptChangedAsync(
                referenceType: ReferenceTypes.Receipt,
                referenceId: receipt.Id.ToString(),
                includeApprovalQueue: true,
                includeGlobalList: true,
                cancellationToken: ct);
        }

        public async Task<AccountsReceiptSummaryDto> RetryAccountsReceiptSyncAsync(long id, long currentUserId, CancellationToken ct = default)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var receipt = await db.AccountsReceipts
                .Include(r => r.DestinationAccount)
                .Include(r => r.DestinationBank)
                .FirstOrDefaultAsync(r => r.Id == id, ct);

            if (receipt == null)
                throw new KeyNotFoundException($"Accounts receipt with ID {id} not found.");

            if (receipt.SyncStatus == "Synced")
            {
                return new AccountsReceiptSummaryDto(
                    receipt.Id, receipt.ReferenceId, receipt.ReceiptNumber,
                    receipt.DestinationAccountId, receipt.DestinationAccount?.Name,
                    receipt.DestinationBankId, receipt.DestinationBank?.BankName,
                    receipt.DestinationType == "bank" ? "bank" : "cash",
                    receipt.Amount, receipt.Narration, receipt.Status, receipt.CreatedAt, null,
                    receipt.SalesmanId, receipt.SalesmanName, receipt.ClientType, receipt.HeadId, receipt.AgentId,
                    receipt.ClientName, receipt.SyncStatus, receipt.SalesPortalReceiptId, receipt.SalesPortalDocumentNumber,
                    receipt.FailureReason, receipt.ReceiptDate, receipt.ReceiptCategory.ToString()
                );
            }

            if (receipt.Status?.Equals("pending", StringComparison.OrdinalIgnoreCase) == true ||
                receipt.Status?.Equals("rejected", StringComparison.OrdinalIgnoreCase) == true)
            {
                throw new InvalidOperationException("Receipt must be approved by a Master Accountant before syncing to Sales Portal.");
            }

            if (receipt.ClientType != "customer" || !receipt.HeadId.HasValue || !receipt.SalesmanId.HasValue)
            {
                throw new InvalidOperationException("Only unsynced customer receipts can be retried.");
            }

            var isBank = receipt.DestinationType == "bank" || receipt.DestinationBankId.HasValue;
            var bankName = receipt.DestinationBank?.BankName;

            var internalReq = new TexasAccountsPortal.Contracts.SalesEntries.CreateInternalReceiptRequest(
                SalesmanId: receipt.SalesmanId.Value,
                HeadId: receipt.HeadId.Value,
                Amount: receipt.Amount,
                PaymentMode: isBank ? "online" : "cash",
                DestinationAccountId: isBank ? null : receipt.DestinationAccountId,
                DestinationBankId: isBank ? receipt.DestinationBankId : null,
                DestinationName: isBank ? bankName : "Cash Account",
                Notes: receipt.Narration,
                PaymentProof: receipt.PaymentProof,
                ExternalReference: $"ARCPT-{receipt.Id}",
                ReceiptDate: receipt.ReceiptDate ?? receipt.CreatedAt
            );

            try
            {
                var spReceipt = await _salesPortalClient.CreateReceiptAsync(internalReq, ct);
                if (spReceipt != null)
                {
                    receipt.SalesPortalReceiptId = spReceipt.ReceiptId;
                    receipt.SalesPortalDocumentNumber = spReceipt.DocumentNumber;
                    receipt.PaymentProof = spReceipt.PaymentProof ?? receipt.PaymentProof;
                    receipt.SyncStatus = "Synced";
                    receipt.Status = "success";
                    receipt.FailureReason = null;
                    await db.SaveChangesAsync(ct);

                    var smSuffix = !string.IsNullOrWhiteSpace(receipt.SalesmanName) ? $" (Salesman:{receipt.SalesmanName.Trim()})" : "";
                    var clName = !string.IsNullOrWhiteSpace(receipt.ClientName) ? receipt.ClientName.Trim() : "Customer";
                    var clEnding = clName.EndsWith('.') ? "" : ".";
                    var retryDesc = $"Customer receipt [{spReceipt.DocumentNumber ?? receipt.ReceiptNumber}] for {clName}{clEnding}{smSuffix}";
                    if (!string.IsNullOrWhiteSpace(receipt.Narration) && !receipt.Narration.StartsWith("Payment Receipt from", StringComparison.OrdinalIgnoreCase) && !receipt.Narration.Equals("Payment Collection", StringComparison.OrdinalIgnoreCase))
                    {
                        retryDesc += $" {receipt.Narration.Trim()}";
                    }

                    var idempotencyKey = $"accounts-receipt-customer-{receipt.Id}-retry";
                    var transactionRequest = new TexasAccountsPortal.Contracts.Transactions.CreateIncomingTransactionRequest(
                        DestinationAccountId: isBank ? null : receipt.DestinationAccountId,
                        DestinationBankId: isBank ? receipt.DestinationBankId : null,
                        Amount: receipt.Amount,
                        PaymentMethod: isBank ? "bank" : "cash",
                        ReferenceType: "receipt",
                        ReferenceId: receipt.ReferenceId,
                        Description: retryDesc,
                        RecipientType: "Head",
                        RecipientId: receipt.HeadId
                    );

                    await _postingService.PostIncomingTransactionAsync(transactionRequest, currentUserId, idempotencyKey, ReceiptOrigin.ClientWallet, ct);
                }
            }
            catch (Exception ex)
            {
                receipt.SyncStatus = "Failed";
                receipt.FailureReason = ex.Message;
                await db.SaveChangesAsync(ct);
                throw new InvalidOperationException($"Retry sync failed: {ex.Message}");
            }

            return new AccountsReceiptSummaryDto(
                receipt.Id, receipt.ReferenceId, receipt.ReceiptNumber,
                receipt.DestinationAccountId, receipt.DestinationAccount?.Name,
                receipt.DestinationBankId, receipt.DestinationBank?.BankName,
                receipt.DestinationType == "bank" ? "bank" : "cash",
                receipt.Amount, receipt.Narration, receipt.Status, receipt.CreatedAt, null,
                receipt.SalesmanId, receipt.SalesmanName, receipt.ClientType, receipt.HeadId, receipt.AgentId,
                receipt.ClientName, receipt.SyncStatus, receipt.SalesPortalReceiptId, receipt.SalesPortalDocumentNumber,
                receipt.FailureReason, receipt.ReceiptDate
            );
        }

        public async Task<PagedResponse<SalesmanClientSummaryDto>> GetSalesmanClientsAsync(long salesmanId, string clientType, string? search, int page, int pageSize, CancellationToken ct = default)
        {
            pageSize = Math.Clamp(pageSize, 1, 500);
            page = Math.Max(1, page);

            if (string.Equals(clientType, "agent", StringComparison.OrdinalIgnoreCase))
            {
                using var db = _dbContextFactory.CreateDbContext();
                var q = db.Agents.AsNoTracking().Where(a => salesmanId <= 0 || a.SalesmanId == salesmanId);
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var s = search.Trim();
                    q = q.Where(a => EF.Functions.Like(a.FirstName, $"%{s}%") ||
                                     EF.Functions.Like(a.LastName, $"%{s}%") ||
                                     (a.PhoneNo != null && EF.Functions.Like(a.PhoneNo, $"%{s}%")) ||
                                     (a.EmailId != null && EF.Functions.Like(a.EmailId, $"%{s}%")));
                }

                var total = await q.CountAsync(ct);
                var items = await q
                    .OrderBy(a => a.FirstName).ThenBy(a => a.LastName)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .Select(a => new SalesmanClientSummaryDto(
                        a.Id,
                        (a.FirstName + " " + a.LastName).Trim(),
                        a.PhoneNo,
                        a.EmailId,
                        "agent",
                        a.Wallet,
                        a.SalesmanId,
                        a.IsVerified ? "active" : "unverified"
                    ))
                    .ToListAsync(ct);

                return PagedResponse<SalesmanClientSummaryDto>.Create(items, total, page, pageSize);
            }
            else
            {
                var headsResponse = await _salesPortalClient.GetSalesmanHeadsAsync(salesmanId, search, page, pageSize, ct);
                var items = (headsResponse?.Items ?? new List<HeadSummaryResponse>()).Select(h => new SalesmanClientSummaryDto(
                    h.Id,
                    $"{h.FirstName} {h.LastName}".Trim(),
                    h.MobileNo,
                    h.Email,
                    "customer",
                    h.Wallet,
                    salesmanId,
                    h.Status
                )).ToList();

                return PagedResponse<SalesmanClientSummaryDto>.Create(items, headsResponse?.TotalCount ?? 0, page, pageSize);
            }
        }


                public async Task<PagedResponse<QuotationSummaryResponse>> GetQuotationsAsync(int page, int pageSize, string? search, string? clientType, long? salesmanId, DateTime? startDate = null, DateTime? endDate = null, string? status = null, CancellationToken ct = default)

        {
            return await _salesPortalClient.GetQuotationsAsync(page, pageSize, search, clientType, salesmanId, startDate, endDate, status, ct);
        }

        public async Task<QuotationDetailResponse?> GetQuotationByIdAsync(string idOrDoc, CancellationToken ct)
        {
            return await _salesPortalClient.GetQuotationByIdAsync(idOrDoc, ct);
        }

        public async Task<byte[]?> GetQuotationPdfAsync(string idOrDoc, CancellationToken ct)
        {
            return await _salesPortalClient.GetQuotationPdfAsync(idOrDoc, ct);
        }

        public async Task<bool> UpdateQuotationStatusAsync(string idOrDoc, string status, string? note = null, CancellationToken ct = default)
        {
            return await _salesPortalClient.UpdateQuotationStatusAsync(idOrDoc, status, note, ct);
        }

        public async Task<bool> AddProfitAdjustmentAsync(SalesmanProfitAdjustmentRequest request, long currentUserId, CancellationToken ct = default)
        {
            var reqWithUser = request with { CreatedByUserId = currentUserId };
            return await _salesPortalClient.AddProfitAdjustmentAsync(reqWithUser, ct);
        }

        public async Task<IEnumerable<SalesmanProfitAdjustmentHistoryResponse>> GetProfitAdjustmentsAsync(
            long? salesmanId = null,
            string? bookingType = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            CancellationToken ct = default)
        {
            try
            {
                var httpResults = await _salesPortalClient.GetProfitAdjustmentsAsync(salesmanId, bookingType, startDate, endDate, ct);
                if (httpResults != null && httpResults.Any())
                {
                    return httpResults;
                }
            }
            catch
            {
                // Fall back to direct database query
            }

            return await QueryProfitAdjustmentsFromDatabaseAsync(salesmanId, bookingType, startDate, endDate, ct);
        }

        private async Task<IEnumerable<SalesmanProfitAdjustmentHistoryResponse>> QueryProfitAdjustmentsFromDatabaseAsync(
            long? salesmanId,
            string? bookingType,
            DateTime? startDate,
            DateTime? endDate,
            CancellationToken ct)
        {
            string? connStr = _configuration?.GetConnectionString("SalesPortalConnection");
            if (string.IsNullOrWhiteSpace(connStr))
            {
                string defaultConn = _configuration?.GetConnectionString("DefaultConnection") ?? "";
                if (defaultConn.Contains("db59296"))
                {
                    connStr = defaultConn.Replace("db59296", "db59312").Replace("mB%38_nTxQ=7", "A-q4+b6XdP_8");
                }
                else if (defaultConn.Contains("db67450"))
                {
                    connStr = defaultConn.Replace("db67450", "db67449").Replace("qL=9+t4S5%Bn", "n#7YD2o%5?Qy");
                }
                else
                {
                    connStr = "Server=2.25.1.36,1433; Database=db59312; User Id=sa; Password=Texas_MSSQL_2026_Secure!; TrustServerCertificate=True; MultipleActiveResultSets=True;";
                }
            }

            var results = new List<SalesmanProfitAdjustmentHistoryResponse>();

            var sql = @"
SELECT 
    a.id,
    a.salesman_profit_record_id AS record_id,
    a.booking_type,
    a.booking_id,
    a.document_number,
    a.salesman_id,
    ISNULL(u.name, 'Salesman') AS salesman_name,
    CASE 
        WHEN LOWER(a.booking_type) LIKE '%visa%' THEN 
            COALESCE(
                NULLIF(TRIM(CONCAT(h_v.first_name, ' ', h_v.last_name)), ''),
                (SELECT TOP 1 NULLIF(TRIM(CONCAT(va.f_name, ' ', va.l_name)), '') FROM sales_visa_applicants va WHERE va.sales_visa_application_id = v.id),
                v.document_number
            )
        WHEN LOWER(a.booking_type) LIKE '%flight%' THEN 
            COALESCE(
                NULLIF(TRIM(CONCAT(h_f.first_name, ' ', h_f.last_name)), ''),
                (SELECT TOP 1 NULLIF(TRIM(fp.passenger_name), '') FROM flight_passengers fp WHERE fp.flight_booking_id = f.id),
                f.document_number
            )
        WHEN LOWER(a.booking_type) LIKE '%hotel%' THEN 
            COALESCE(
                NULLIF(TRIM(CONCAT(h_h.first_name, ' ', h_h.last_name)), ''),
                NULLIF(TRIM(ht.guest_name), ''),
                ht.document_number
            )
        WHEN LOWER(a.booking_type) LIKE '%vfs%' THEN 
            COALESCE(
                NULLIF(TRIM(CONCAT(h_vfs.first_name, ' ', h_vfs.last_name)), ''),
                (SELECT TOP 1 NULLIF(TRIM(vfsa.name), '') FROM vfs_applicants vfsa WHERE vfsa.vfs_appointment_id = vfs.id),
                vfs.name,
                vfs.document_number
            )
        WHEN LOWER(a.booking_type) LIKE '%holiday%' THEN 
            COALESCE(
                NULLIF(TRIM(CONCAT(h_hp.first_name, ' ', h_hp.last_name)), ''),
                NULLIF(TRIM(hp.passenger_name), ''),
                hp.document_number
            )
        WHEN LOWER(a.booking_type) LIKE '%transport%' THEN 
            COALESCE(
                NULLIF(TRIM(CONCAT(h_tr.first_name, ' ', h_tr.last_name)), ''),
                NULLIF(TRIM(tr.name), ''),
                tr.document_number
            )
        WHEN LOWER(a.booking_type) LIKE '%other%' THEN 
            COALESCE(
                NULLIF(TRIM(CONCAT(h_os.first_name, ' ', h_os.last_name)), ''),
                NULLIF(TRIM(os.service_name), ''),
                os.document_number
            )
        ELSE NULL
    END AS client_name,
    ISNULL(r.payable_amount, 0) AS payable_amount,
    ISNULL(r.profit_amount, 0) AS new_profit,
    (ISNULL(r.profit_amount, 0) - a.amount) AS previous_profit,
    a.amount AS delta_amount,
    ISNULL(a.description, '') AS reason,
    a.created_at AS timestamp,
    a.created_by_user_id
FROM salesman_profit_adjustments a
LEFT JOIN salesman_profit_records r ON a.salesman_profit_record_id = r.id
LEFT JOIN users u ON a.salesman_id = u.id
LEFT JOIN sales_visa_applications v ON (LOWER(a.booking_type) LIKE '%visa%' AND (a.booking_id = v.id OR (a.document_number IS NOT NULL AND a.document_number = v.document_number)))
LEFT JOIN heads h_v ON v.head_id = h_v.id
LEFT JOIN flight_bookings f ON (LOWER(a.booking_type) LIKE '%flight%' AND (a.booking_id = f.id OR (a.document_number IS NOT NULL AND a.document_number = f.document_number)))
LEFT JOIN heads h_f ON f.head_id = h_f.id
LEFT JOIN hotel_bookings ht ON (LOWER(a.booking_type) LIKE '%hotel%' AND (a.booking_id = ht.id OR (a.document_number IS NOT NULL AND a.document_number = ht.document_number)))
LEFT JOIN heads h_h ON ht.head_id = h_h.id
LEFT JOIN vfs_appointments vfs ON (LOWER(a.booking_type) LIKE '%vfs%' AND (a.booking_id = vfs.id OR (a.document_number IS NOT NULL AND a.document_number = vfs.document_number)))
LEFT JOIN heads h_vfs ON vfs.head_id = h_vfs.id
LEFT JOIN holiday_packages hp ON (LOWER(a.booking_type) LIKE '%holiday%' AND (a.booking_id = hp.id OR (a.document_number IS NOT NULL AND a.document_number = hp.document_number)))
LEFT JOIN heads h_hp ON hp.head_id = h_hp.id
LEFT JOIN transportations tr ON (LOWER(a.booking_type) LIKE '%transport%' AND (a.booking_id = tr.id OR (a.document_number IS NOT NULL AND a.document_number = tr.document_number)))
LEFT JOIN heads h_tr ON tr.head_id = h_tr.id
LEFT JOIN other_services os ON (LOWER(a.booking_type) LIKE '%other%' AND (a.booking_id = os.id OR (a.document_number IS NOT NULL AND a.document_number = os.document_number)))
LEFT JOIN heads h_os ON os.head_id = h_os.id
WHERE 1=1
";
            if (salesmanId.HasValue) sql += " AND a.salesman_id = @SalesmanId";
            if (!string.IsNullOrWhiteSpace(bookingType)) sql += " AND LOWER(a.booking_type) = LOWER(@BookingType)";
            if (startDate.HasValue) sql += " AND a.created_at >= @StartDate";
            if (endDate.HasValue) sql += " AND a.created_at <= @EndDate";

            sql += " ORDER BY a.created_at DESC";

            try
            {
                await using var accountsDb = await _dbContextFactory.CreateDbContextAsync(ct);
                var accountsUsers = await accountsDb.Users
                    .AsNoTracking()
                    .ToDictionaryAsync(usr => usr.Id, usr => usr.Name, ct);

                using var conn = new Microsoft.Data.SqlClient.SqlConnection(connStr);
                await conn.OpenAsync(ct);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                if (salesmanId.HasValue) cmd.Parameters.AddWithValue("@SalesmanId", salesmanId.Value);
                if (!string.IsNullOrWhiteSpace(bookingType)) cmd.Parameters.AddWithValue("@BookingType", bookingType);
                if (startDate.HasValue) cmd.Parameters.AddWithValue("@StartDate", startDate.Value);
                if (endDate.HasValue) cmd.Parameters.AddWithValue("@EndDate", endDate.Value);

                using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var idVal = reader["id"].ToString() ?? "";
                    long? recId = reader["record_id"] != DBNull.Value ? Convert.ToInt64(reader["record_id"]) : null;
                    var bType = reader["booking_type"] != DBNull.Value ? reader["booking_type"].ToString()! : "";
                    var bId = reader["booking_id"] != DBNull.Value ? Convert.ToInt64(reader["booking_id"]) : 0L;
                    var docNum = reader["document_number"] != DBNull.Value ? reader["document_number"].ToString() : null;
                    var sId = reader["salesman_id"] != DBNull.Value ? Convert.ToInt64(reader["salesman_id"]) : 0L;
                    var sName = reader["salesman_name"] != DBNull.Value ? reader["salesman_name"].ToString() : null;
                    var cName = reader["client_name"] != DBNull.Value ? reader["client_name"].ToString() : null;
                    var payable = reader["payable_amount"] != DBNull.Value ? Convert.ToDecimal(reader["payable_amount"]) : 0m;
                    var prevProfit = reader["previous_profit"] != DBNull.Value ? Convert.ToDecimal(reader["previous_profit"]) : 0m;
                    var newProfit = reader["new_profit"] != DBNull.Value ? Convert.ToDecimal(reader["new_profit"]) : 0m;
                    var delta = reader["delta_amount"] != DBNull.Value ? Convert.ToDecimal(reader["delta_amount"]) : 0m;
                    var reason = reader["reason"] != DBNull.Value ? reader["reason"].ToString()! : "";
                    var timestamp = reader["timestamp"] != DBNull.Value ? Convert.ToDateTime(reader["timestamp"]) : DateTime.UtcNow;
                    // created_by_user_id stores the Accounts Portal user ID who submitted the adjustment.
                    long? createdByUserId = reader["created_by_user_id"] != DBNull.Value ? Convert.ToInt64(reader["created_by_user_id"]) : null;
                    var modBy = createdByUserId.HasValue && accountsUsers.TryGetValue(createdByUserId.Value, out var accUserName) && !string.IsNullOrWhiteSpace(accUserName)
                        ? accUserName
                        : "Master Accountant";

                    results.Add(new SalesmanProfitAdjustmentHistoryResponse(
                        idVal,
                        recId,
                        bType,
                        bId,
                        docNum,
                        sId,
                        sName,
                        cName,
                        payable,
                        prevProfit,
                        newProfit,
                        delta,
                        reason,
                        timestamp,
                        modBy
                    ));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SalesEntriesService] Direct query of profit adjustments failed: {ex.Message}");
            }

            return results;
        }

        public async Task<TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditReportResponse> GetHeadWalletAuditAsync(CancellationToken ct = default)
        {
            await using var dbContext = await _dbContextFactory.CreateDbContextAsync(ct);

            var rawOutbox = await dbContext.OutboxMessages
                .AsNoTracking()
                .Where(m => m.Status != "processed" && (m.MessageType == "CreditHeadWallet" || m.MessageType == "DebitHeadWallet"))
                .OrderByDescending(m => m.OccurredAt)
                .ToListAsync(ct);

            var parsedOutbox = rawOutbox.Select(ParseHeadWalletOutboxMessage).ToList();
            var outboxByHeadId = parsedOutbox
                .Where(o => o.HeadId.HasValue)
                .GroupBy(o => o.HeadId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            var targets = await FetchAllHeadAuditTargetsAsync(dbContext, ct);
            var customerCount = targets.Count(t => t.HeadType == "customer");
            var agentCount = targets.Count(t => t.HeadType == "agent");

            var mismatches = new System.Collections.Concurrent.ConcurrentBag<TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditItem>();
            using var gate = new SemaphoreSlim(6);

            var tasks = targets.Select(async target =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var item = await EvaluateHeadAuditTargetAsync(target, outboxByHeadId, ct);
                    if (item != null)
                    {
                        mismatches.Add(item);
                    }
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks);

            var sortedMismatches = mismatches
                .OrderByDescending(m => Math.Abs(m.AdjustmentDiff))
                .ThenBy(m => m.HeadId)
                .ToList();

            var totalAbs = Math.Round(sortedMismatches.Sum(m => Math.Abs(m.AdjustmentDiff)), 3, MidpointRounding.AwayFromZero);
            var totalNet = Math.Round(sortedMismatches.Sum(m => m.AdjustmentDiff), 3, MidpointRounding.AwayFromZero);

            return new TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditReportResponse(
                GeneratedAtUtc: DateTime.UtcNow,
                TotalHeadsChecked: targets.Count,
                CustomerHeadsChecked: customerCount,
                AgentsChecked: agentCount,
                BalancedHeadsCount: targets.Count - sortedMismatches.Count,
                MismatchedHeadsCount: sortedMismatches.Count,
                TotalAbsoluteDiscrepancy: totalAbs,
                TotalNetDiscrepancy: totalNet,
                UnprocessedOutboxCount: parsedOutbox.Count,
                FailedOutboxCount: parsedOutbox.Count(o => string.Equals(o.Status, "failed", StringComparison.OrdinalIgnoreCase)),
                Mismatches: sortedMismatches,
                UnprocessedOutboxMessages: parsedOutbox
            );
        }

        public async Task<TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxResponse> RetryHeadWalletOutboxAsync(
            TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxRequest? request = null,
            CancellationToken ct = default)
        {
            await using var dbContext = await _dbContextFactory.CreateDbContextAsync(ct);

            var query = dbContext.OutboxMessages
                .Where(m => m.MessageType == "CreditHeadWallet" || m.MessageType == "DebitHeadWallet");

            var requestedIds = request?.OutboxIds?.Where(id => id != Guid.Empty).Distinct().ToList();
            if (requestedIds != null && requestedIds.Count > 0)
            {
                query = query.Where(m => requestedIds.Contains(m.Id) && m.Status != "processed");
            }
            else if (request?.IncludePending == true)
            {
                query = query.Where(m => m.Status == "failed" || m.Status == "pending");
            }
            else
            {
                query = query.Where(m => m.Status == "failed");
            }

            var messages = await query.OrderBy(m => m.OccurredAt).ToListAsync(ct);
            var results = new List<TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxResultItem>(messages.Count);

            foreach (var msg in messages)
            {
                var previousStatus = msg.Status;
                var parsed = ParseHeadWalletOutboxMessage(msg);
                msg.AttemptCount += 1;
                msg.LastAttemptAt = DateTime.UtcNow;

                try
                {
                    if (!parsed.HeadId.HasValue || parsed.HeadId.Value <= 0 || !parsed.Amount.HasValue || parsed.Amount.Value <= 0)
                    {
                        throw new InvalidOperationException("Outbox payload is missing valid HeadId or positive Amount.");
                    }

                    var reason = string.IsNullOrWhiteSpace(parsed.Reason)
                        ? $"Manual outbox retry ({msg.Id})"
                        : parsed.Reason;

                    if (string.Equals(msg.MessageType, "DebitHeadWallet", StringComparison.Ordinal))
                    {
                        await _salesPortalClient.DebitHeadWalletAsync(parsed.HeadId.Value, parsed.Amount.Value, reason, msg.Id.ToString(), ct);
                    }
                    else
                    {
                        await _salesPortalClient.CreditHeadWalletAsync(parsed.HeadId.Value, parsed.Amount.Value, reason, msg.Id.ToString(), ct);
                    }

                    msg.Status = "processed";
                    msg.ProcessedAt = DateTime.UtcNow;
                    msg.LastError = null;
                    await dbContext.SaveChangesAsync(ct);

                    results.Add(new TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxResultItem(
                        OutboxId: msg.Id,
                        MessageType: msg.MessageType,
                        HeadId: parsed.HeadId,
                        Amount: parsed.Amount,
                        PreviousStatus: previousStatus,
                        NewStatus: msg.Status,
                        Succeeded: true,
                        Error: null
                    ));
                }
                catch (Exception ex)
                {
                    msg.Status = "failed";
                    msg.LastError = ex.Message;
                    await dbContext.SaveChangesAsync(ct);

                    results.Add(new TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxResultItem(
                        OutboxId: msg.Id,
                        MessageType: msg.MessageType,
                        HeadId: parsed.HeadId,
                        Amount: parsed.Amount,
                        PreviousStatus: previousStatus,
                        NewStatus: msg.Status,
                        Succeeded: false,
                        Error: ex.Message
                    ));
                }
            }

            var succeeded = results.Count(r => r.Succeeded);
            return new TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxResponse(
                AttemptedCount: results.Count,
                SucceededCount: succeeded,
                FailedCount: results.Count - succeeded,
                Results: results
            );
        }

        public async Task<TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletResponse> ReconcileHeadWalletAsync(
            TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletRequest request,
            CancellationToken ct = default)
        {
            if (request == null || request.HeadId <= 0)
            {
                throw new InvalidOperationException("A valid positive HeadId is required.");
            }

            var headEntity = await _salesPortalClient.GetHeadByIdAsync(request.HeadId, ct);
            if (headEntity == null)
            {
                throw new InvalidOperationException($"Customer head #{request.HeadId} was not found.");
            }

            var headName = $"{headEntity.FirstName} {headEntity.LastName}".Trim();
            var emptyOutbox = new Dictionary<long, List<TexasAccountsPortal.Contracts.Reporting.UnprocessedHeadOutboxItem>>();
            var target = (request.HeadId, string.IsNullOrWhiteSpace(headName) ? $"Head #{request.HeadId}" : headName, "customer");

            var before = await EvaluateHeadAuditTargetAsync(target, emptyOutbox, ct);
            if (before == null)
            {
                if (request.ExpectedAdjustmentDiff.HasValue && Math.Abs(request.ExpectedAdjustmentDiff.Value) >= 0.001m)
                {
                    throw new InvalidOperationException($"Expected adjustment diff {request.ExpectedAdjustmentDiff.Value:0.000}, but head #{request.HeadId} is already balanced (0.000).");
                }

                return new TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletResponse(
                    HeadId: request.HeadId,
                    PreviousLiveWallet: headEntity.Wallet,
                    RealLedgerNet: headEntity.Wallet,
                    PreviousAdjustmentDiff: 0m,
                    AppliedAdjustment: 0m,
                    Action: "None",
                    NewLiveWallet: headEntity.Wallet,
                    NewAdjustmentDiff: 0m,
                    AlreadyBalanced: true
                );
            }

            if (request.ExpectedAdjustmentDiff.HasValue &&
                Math.Abs(before.AdjustmentDiff - request.ExpectedAdjustmentDiff.Value) >= 0.001m)
            {
                throw new InvalidOperationException($"Expected adjustment diff {request.ExpectedAdjustmentDiff.Value:0.000}, but live audit shows {before.AdjustmentDiff:0.000}.");
            }

            var reason = string.IsNullOrWhiteSpace(request.Reason)
                ? $"Reconciliation alignment to ledger sum for Head #{request.HeadId}"
                : request.Reason.Trim();

            string action;
            decimal applied;
            if (before.AdjustmentDiff > 0)
            {
                applied = -before.AdjustmentDiff;
                action = "DebitHeadWallet";
                await _salesPortalClient.DebitHeadWalletAsync(request.HeadId, before.AdjustmentDiff, reason, ct);
            }
            else
            {
                applied = -before.AdjustmentDiff;
                action = "CreditHeadWallet";
                await _salesPortalClient.CreditHeadWalletAsync(request.HeadId, -before.AdjustmentDiff, reason, ct);
            }

            var afterHead = await _salesPortalClient.GetHeadByIdAsync(request.HeadId, ct);
            var afterAudit = await EvaluateHeadAuditTargetAsync(target, emptyOutbox, ct);

            return new TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletResponse(
                HeadId: request.HeadId,
                PreviousLiveWallet: before.LiveWallet,
                RealLedgerNet: before.RealLedgerNet,
                PreviousAdjustmentDiff: before.AdjustmentDiff,
                AppliedAdjustment: applied,
                Action: action,
                NewLiveWallet: afterHead?.Wallet ?? before.RealLedgerNet,
                NewAdjustmentDiff: afterAudit?.AdjustmentDiff ?? 0m,
                AlreadyBalanced: false
            );
        }

        private async Task<List<(long Id, string Name, string HeadType)>> FetchAllHeadAuditTargetsAsync(
            AccountsDbContext dbContext,
            CancellationToken ct)
        {
            var targetsByKey = new Dictionary<(long Id, string HeadType), string>();
            const int pageSize = 500;
            for (var page = 1; page <= 100; page++)
            {
                var batch = await _salesPortalClient.GetHeadsAsync(page, pageSize, null, null, null, ct);
                if (batch?.Items == null || batch.Items.Count == 0)
                {
                    break;
                }

                foreach (var h in batch.Items)
                {
                    var normalizedType = string.Equals(h.Type, "agent", StringComparison.OrdinalIgnoreCase)
                        ? "agent"
                        : "customer";
                    var name = $"{h.FirstName} {h.LastName}".Trim();
                    targetsByKey[(h.Id, normalizedType)] = string.IsNullOrWhiteSpace(name) ? $"Head #{h.Id}" : name;
                }

                if (batch.Items.Count < pageSize || (batch.TotalCount > 0 && page * pageSize >= batch.TotalCount))
                {
                    break;
                }
            }

            var agents = await dbContext.Agents.AsNoTracking().ToListAsync(ct);
            foreach (var agent in agents)
            {
                var key = (agent.Id, "agent");
                if (!targetsByKey.ContainsKey(key))
                {
                    var name = agent.GetFullName();
                    targetsByKey[key] = string.IsNullOrWhiteSpace(name) ? $"Agent #{agent.Id}" : name;
                }
            }

            return targetsByKey
                .Select(kvp => (kvp.Key.Id, kvp.Value, kvp.Key.HeadType))
                .OrderBy(t => t.HeadType)
                .ThenBy(t => t.Id)
                .ToList();
        }

        private async Task<TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditItem?> EvaluateHeadAuditTargetAsync(
            (long Id, string Name, string HeadType) target,
            Dictionary<long, List<TexasAccountsPortal.Contracts.Reporting.UnprocessedHeadOutboxItem>> outboxByHeadId,
            CancellationToken ct)
        {
            var queryType = target.HeadType == "agent" ? "agent" : null;
            var ledger = await GetHeadLedgerAsync(target.Id, queryType, 1, 5000, ct);

            var adjustmentEntry = ledger.Items.FirstOrDefault(e =>
                string.Equals(e.Type, "adjustment", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.Description, "Balance adjustment (legacy)", StringComparison.Ordinal));

            if (adjustmentEntry == null)
            {
                return null;
            }

            var realEntries = ledger.Items
                .Where(e => !ReferenceEquals(e, adjustmentEntry) && !string.Equals(e.Type, "opening", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var realCredits = Math.Round(realEntries.Sum(e => e.Credit), 3, MidpointRounding.AwayFromZero);
            var realDebits = Math.Round(realEntries.Sum(e => e.Debit), 3, MidpointRounding.AwayFromZero);
            var realNet = Math.Round(realCredits - realDebits, 3, MidpointRounding.AwayFromZero);
            var adjDiff = Math.Round(adjustmentEntry.Credit - adjustmentEntry.Debit, 3, MidpointRounding.AwayFromZero);
            var liveWallet = Math.Round(realNet + adjDiff, 3, MidpointRounding.AwayFromZero);

            var headOutbox = (target.HeadType == "customer" && outboxByHeadId.TryGetValue(target.Id, out var matched))
                ? matched
                : new List<TexasAccountsPortal.Contracts.Reporting.UnprocessedHeadOutboxItem>();

            var failedCount = headOutbox.Count(o => string.Equals(o.Status, "failed", StringComparison.OrdinalIgnoreCase));
            var latestOutbox = headOutbox.FirstOrDefault();
            var truncated = ledger.TotalCount > ledger.Items.Count;

            return new TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditItem(
                HeadId: target.Id,
                Name: target.Name,
                HeadType: target.HeadType,
                LiveWallet: liveWallet,
                RealLedgerNet: realNet,
                AdjustmentDiff: adjDiff,
                RealCredits: realCredits,
                RealDebits: realDebits,
                EntryCount: realEntries.Count,
                UnprocessedOutboxCount: headOutbox.Count,
                FailedOutboxCount: failedCount,
                LatestOutboxStatus: latestOutbox?.Status,
                LatestOutboxError: latestOutbox?.LastError,
                SuspectedCause: ClassifyWalletDiscrepancy(adjDiff, realCredits, realDebits, headOutbox),
                Truncated: truncated
            );
        }

        private static string ClassifyWalletDiscrepancy(
            decimal adjDiff,
            decimal realCredits,
            decimal realDebits,
            List<TexasAccountsPortal.Contracts.Reporting.UnprocessedHeadOutboxItem> headOutbox)
        {
            if (headOutbox.Count > 0)
            {
                var unappliedNet = headOutbox.Sum(o =>
                {
                    var amt = o.Amount ?? 0m;
                    return string.Equals(o.MessageType, "DebitHeadWallet", StringComparison.OrdinalIgnoreCase) ? -amt : amt;
                });
                return $"Unprocessed outbox sync ({headOutbox.Count} msg, unapplied {unappliedNet:+0.000;-0.000;0.000} BHD)";
            }

            if (realCredits == 0m && realDebits == 0m && Math.Abs(adjDiff) >= 0.001m)
            {
                return "Opening or legacy wallet balance without recorded ledger entries";
            }

            return "Ledger discrepancy (unlogged wallet update, deleted record, or historical sync gap)";
        }

        private static TexasAccountsPortal.Contracts.Reporting.UnprocessedHeadOutboxItem ParseHeadWalletOutboxMessage(OutboxMessage msg)
        {
            long? headId = long.TryParse(msg.AggregateId, out var aggId) ? aggId : null;
            decimal? amount = null;
            string? reason = null;

            if (!string.IsNullOrWhiteSpace(msg.Payload))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(msg.Payload);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        foreach (var prop in root.EnumerateObject())
                        {
                            if (string.Equals(prop.Name, "HeadId", StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetInt64(out var parsedId))
                            {
                                headId = parsedId;
                            }
                            else if (string.Equals(prop.Name, "Amount", StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetDecimal(out var parsedAmt))
                            {
                                amount = parsedAmt;
                            }
                            else if (string.Equals(prop.Name, "Reason", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                reason = prop.Value.GetString();
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore malformed JSON payloads in diagnostic report
                }
            }

            return new TexasAccountsPortal.Contracts.Reporting.UnprocessedHeadOutboxItem(
                OutboxId: msg.Id,
                MessageType: msg.MessageType,
                HeadId: headId,
                Amount: amount,
                Reason: reason,
                Status: msg.Status,
                AttemptCount: msg.AttemptCount,
                LastError: msg.LastError,
                OccurredAtUtc: msg.OccurredAt,
                LastAttemptAtUtc: msg.LastAttemptAt
            );
        }

        public static string BuildHeadWalletAuditCsv(TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditReportResponse report)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("HeadId,Name,HeadType,LiveWallet,RealLedgerNet,AdjustmentDiff,RealCredits,RealDebits,EntryCount,UnprocessedOutboxCount,FailedOutboxCount,LatestOutboxStatus,LatestOutboxError,SuspectedCause,Truncated");
            foreach (var item in report.Mismatches)
            {
                sb.AppendLine(string.Join(",",
                    item.HeadId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    EscapeCsvField(item.Name),
                    EscapeCsvField(item.HeadType),
                    item.LiveWallet.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    item.RealLedgerNet.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    item.AdjustmentDiff.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    item.RealCredits.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    item.RealDebits.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                    item.EntryCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    item.UnprocessedOutboxCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    item.FailedOutboxCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    EscapeCsvField(item.LatestOutboxStatus),
                    EscapeCsvField(item.LatestOutboxError),
                    EscapeCsvField(item.SuspectedCause),
                    item.Truncated ? "true" : "false"
                ));
            }
            return sb.ToString();
        }

        private static string EscapeCsvField(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }

            var needsQuotes = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            return needsQuotes ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
        }

    }
}

