using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TexasAccountsPortal.Application.Features.Documents.Models;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Application.Features.Documents.Builders;

public class PendingApprovalsReportDocumentBuilder : IDocumentBuilder
{
    private readonly IAccountsDbContext _dbContext;
    private readonly DocumentOptions _options;
    private readonly ISalesPortalClient? _salesPortalClient;

    private static readonly HashSet<string> SupportedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "pending-approvals", "pending-approval", "approvals", "approvals-summary", "approval-audit", "pending"
    };

    // Booking supplier payments (normally approved by regular accountants) and mirror
    // transactions of Expenses / SupplierPayments / Payroll do not belong in Section 3.
    private static readonly HashSet<TransactionReferenceType> ExcludedTransactionReferenceTypes = new()
    {
        TransactionReferenceType.Visa,
        TransactionReferenceType.Flight,
        TransactionReferenceType.Hotel,
        TransactionReferenceType.Holiday,
        TransactionReferenceType.Transport,
        TransactionReferenceType.Vfs,
        TransactionReferenceType.Other,
        TransactionReferenceType.Sale,
        TransactionReferenceType.Receipt,
        TransactionReferenceType.Expense,
        TransactionReferenceType.SupplierWallet,
        TransactionReferenceType.SupplierCreditClearance,
        TransactionReferenceType.SupplierPayment,
        TransactionReferenceType.Salary
    };

    public PendingApprovalsReportDocumentBuilder(
        IAccountsDbContext dbContext,
        IOptions<DocumentOptions> options,
        ISalesPortalClient? salesPortalClient = null)
    {
        _dbContext = dbContext;
        _options = options.Value ?? new DocumentOptions();
        _salesPortalClient = salesPortalClient;
    }

    private static string NormalizeType(string type)
    {
        if (string.IsNullOrWhiteSpace(type)) return string.Empty;
        var key = type.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");
        if (key is "pendingapprovals" or "pendingapproval" or "approvals" or "approvalssummary" or "approvalaudit" or "pending") return "pending-approvals";
        return key;
    }

    public bool CanBuild(string category, string type)
    {
        var norm = NormalizeType(type);
        return string.Equals(category, "report", StringComparison.OrdinalIgnoreCase) && SupportedTypes.Contains(norm);
    }

    public async Task<DocumentDataModel?> BuildAsync(DocumentBuildArgs args, CancellationToken ct = default)
    {
        var q = args.QueryParams;

        var model = new DocumentDataModel
        {
            Category = "Report",
            Title = "APPROVALS AUDIT STATEMENT",
            Subtitle = "Texas Accounts Portal — Master Accountant Review Log & Transaction Audit Trail",
            PreparedBy = "Texas Accounts Portal",
            Date = BahrainTime.Now,
            Options = _options
        };

        string statusFilter = q.TryGetValue("status", out var stVal) && !string.IsNullOrWhiteSpace(stVal) ? stVal.ToLowerInvariant() : "pending";
        DateTime? start = q.TryGetValue("startDate", out var sStr) && DateTime.TryParse(sStr, out var sDt) ? sDt : null;
        DateTime? end = q.TryGetValue("endDate", out var eStr) && DateTime.TryParse(eStr, out var eDt) ? eDt : null;
        bool approvedTodayOnly = q.TryGetValue("approvedToday", out var atStr) && (atStr == "true" || atStr == "1");

        DateTime today = BahrainTime.Today;
        bool isApprovedToday = approvedTodayOnly || statusFilter == "approved_today";
        bool isApprovedStatus = isApprovedToday || statusFilter == "approved" || statusFilter == "approved_all";
        bool isRejectedToday = statusFilter == "rejected_today";
        bool isRejectedStatus = isRejectedToday || statusFilter == "rejected" || statusFilter == "rejected_all";

        if (isApprovedToday)
        {
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Status", "APPROVED TODAY"));
            start = today;
            end = today;
        }
        else if (isRejectedToday)
        {
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Status", "REJECTED TODAY"));
            start = today;
            end = today;
        }
        else if (statusFilter == "all" || statusFilter == "all_statuses")
        {
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Status", "ALL STATUSES"));
        }
        else if (isApprovedStatus)
        {
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Status", "APPROVED"));
        }
        else if (isRejectedStatus)
        {
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Status", "REJECTED"));
        }
        else
        {
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Status", "PENDING REVIEW"));
        }

        if (start.HasValue) model.ActiveFilters.Add(new KeyValuePair<string, string>("From Date", start.Value.ToString("dd/MM/yyyy")));
        if (end.HasValue) model.ActiveFilters.Add(new KeyValuePair<string, string>("To Date", end.Value.ToString("dd/MM/yyyy")));

        // DB timestamps are UTC while filters are Bahrain calendar dates (UTC+3).
        var (startUtc, endUtc) = BahrainTime.GetUtcRange(start, end);

        // Load reference lookup dictionaries
        var headersDict = await _dbContext.ExpenseHeaders.AsNoTracking().ToDictionaryAsync(h => h.Id, h => h, ct);
        var allUsers = await _dbContext.Users.AsNoTracking().ToListAsync(ct);
        var usersDict = allUsers.ToDictionary(u => u.Id, u => u.Name ?? u.Email);
        var masterUserIds = allUsers.Where(u => u.IsMasterAccountant()).Select(u => u.Id).ToHashSet();
        var banksDict = await _dbContext.Banks.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.BankName, ct);
        var accountsDict = await _dbContext.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var suppliersDict = await _dbContext.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var agentsDict = await _dbContext.Agents.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.GetFullName(), ct);

        var auditEntries = new List<AuditRowItem>();

        // 1. PendingApprovals (Entity Registrations)
        var paQuery = _dbContext.PendingApprovals.AsNoTracking();
        if (statusFilter == "pending") paQuery = paQuery.Where(p => p.Status == "pending");
        else if (isApprovedStatus) paQuery = paQuery.Where(p => p.Status == "approved");
        else if (isRejectedStatus) paQuery = paQuery.Where(p => p.Status == "rejected");

        if (startUtc.HasValue) paQuery = paQuery.Where(p => (p.ReviewedAt ?? p.SubmittedAt) >= startUtc.Value);
        if (endUtc.HasValue) paQuery = paQuery.Where(p => (p.ReviewedAt ?? p.SubmittedAt) <= endUtc.Value);

        var paList = await paQuery.ToListAsync(ct);
        foreach (var pa in paList)
        {
            string entityType = pa.EntityType.ToUpperInvariant();
            string partyName = "N/A";
            string paNote = "Entity registration request";
            try
            {
                using var doc = JsonDocument.Parse(pa.PayloadJson);
                var root = doc.RootElement;
                if (root.TryGetProperty("AgencyName", out var agName)) partyName = agName.GetString() ?? partyName;
                else if (root.TryGetProperty("agencyName", out var agName2)) partyName = agName2.GetString() ?? partyName;
                else if (root.TryGetProperty("Name", out var n1)) partyName = n1.GetString() ?? partyName;
                else if (root.TryGetProperty("name", out var n2)) partyName = n2.GetString() ?? partyName;
                else if (root.TryGetProperty("BankName", out var bn1)) partyName = bn1.GetString() ?? partyName;
                else if (root.TryGetProperty("bankName", out var bn2)) partyName = bn2.GetString() ?? partyName;
                else if (root.TryGetProperty("FirstName", out var fn) && root.TryGetProperty("LastName", out var ln)) partyName = $"{fn.GetString()} {ln.GetString()}".Trim();

                if (root.TryGetProperty("Description", out var desc1) && !string.IsNullOrWhiteSpace(desc1.GetString())) paNote = desc1.GetString()!.Trim();
                else if (root.TryGetProperty("description", out var desc2) && !string.IsNullOrWhiteSpace(desc2.GetString())) paNote = desc2.GetString()!.Trim();
                else if (root.TryGetProperty("Notes", out var notes1) && !string.IsNullOrWhiteSpace(notes1.GetString())) paNote = notes1.GetString()!.Trim();
                else if (root.TryGetProperty("notes", out var notes2) && !string.IsNullOrWhiteSpace(notes2.GetString())) paNote = notes2.GetString()!.Trim();
                else if (root.TryGetProperty("Note", out var note1) && !string.IsNullOrWhiteSpace(note1.GetString())) paNote = note1.GetString()!.Trim();
                else if (root.TryGetProperty("note", out var note2) && !string.IsNullOrWhiteSpace(note2.GetString())) paNote = note2.GetString()!.Trim();
            }
            catch {}

            auditEntries.Add(new AuditRowItem
            {
                Date = pa.ReviewedAt ?? pa.SubmittedAt,
                Category = $"{entityType} REGISTRATION",
                DocumentNo = pa.DocumentNumber ?? $"PA-{pa.Id}",
                Party = partyName,
                Description = paNote,
                Amount = null,
                SubmittedBy = pa.SubmittedByName,
                Status = pa.Status.ToUpperInvariant()
            });
        }

        // 2. Expenses (Payment Vouchers, excluding Contra transfers which appear in Transactions)
        var expQuery = _dbContext.Expenses.AsNoTracking();
        if (statusFilter == "pending") expQuery = expQuery.Where(e => e.Status == ExpenseStatus.PendingApproval);
        else if (isApprovedStatus) expQuery = expQuery.Where(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted);
        else if (isRejectedStatus) expQuery = expQuery.Where(e => e.Status == ExpenseStatus.Rejected);

        if (isRejectedStatus)
        {
            if (startUtc.HasValue) expQuery = expQuery.Where(e => (e.RejectedAt ?? e.CreatedAt) >= startUtc.Value);
            if (endUtc.HasValue) expQuery = expQuery.Where(e => (e.RejectedAt ?? e.CreatedAt) <= endUtc.Value);
        }
        else if (isApprovedStatus)
        {
            if (startUtc.HasValue) expQuery = expQuery.Where(e => (e.ApprovedAt ?? e.CreatedAt) >= startUtc.Value);
            if (endUtc.HasValue) expQuery = expQuery.Where(e => (e.ApprovedAt ?? e.CreatedAt) <= endUtc.Value);
        }
        else
        {
            if (startUtc.HasValue) expQuery = expQuery.Where(e => e.ExpenseDate >= startUtc.Value);
            if (endUtc.HasValue) expQuery = expQuery.Where(e => e.ExpenseDate <= endUtc.Value);
        }

        var expList = await expQuery.ToListAsync(ct);
        foreach (var exp in expList)
        {
            headersDict.TryGetValue(exp.ExpenseCategoryId, out var header);
            if (header != null && (string.Equals(header.Category, "Contra", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(header.Name, "Internal Contra Transfer", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string catLabel = header != null ? $"{header.Name} ({header.Category})" : $"Category #{exp.ExpenseCategoryId}";
            usersDict.TryGetValue(exp.CreatedBy, out var submitter);
            string expNote = !string.IsNullOrWhiteSpace(exp.Description) && !string.IsNullOrWhiteSpace(exp.Notes) && !string.Equals(exp.Description.Trim(), exp.Notes.Trim(), StringComparison.OrdinalIgnoreCase)
                ? $"{exp.Description.Trim()} ({exp.Notes.Trim()})"
                : (!string.IsNullOrWhiteSpace(exp.Description) ? exp.Description.Trim() : (!string.IsNullOrWhiteSpace(exp.Notes) ? exp.Notes.Trim() : "—"));

            auditEntries.Add(new AuditRowItem
            {
                Date = isRejectedStatus ? (exp.RejectedAt ?? exp.CreatedAt) : (isApprovedStatus ? (exp.ApprovedAt ?? exp.CreatedAt) : exp.ExpenseDate),
                Category = "PAYMENT VOUCHER",
                DocumentNo = exp.ExpenseNumber,
                Party = catLabel,
                Description = expNote,
                Amount = exp.Amount,
                SubmittedBy = submitter ?? $"Staff #{exp.CreatedBy}",
                Status = exp.Status.ToString().ToUpperInvariant()
            });
        }

        // 3. Transactions (Direct Treasury Movements: Contra & non-booking/non-mirror Outgoing)
        var txnQuery = _dbContext.Transactions.AsNoTracking().Where(t => t.TransactionType == FinancialTransactionType.Outgoing || t.TransactionType == FinancialTransactionType.Contra);
        if (statusFilter == "pending") txnQuery = txnQuery.Where(t => t.Status == FinancialTransactionStatus.Pending);
        else if (isApprovedStatus) txnQuery = txnQuery.Where(t => t.Status == FinancialTransactionStatus.Approved);
        else if (isRejectedStatus) txnQuery = txnQuery.Where(t => t.Status == FinancialTransactionStatus.Rejected);

        if (isRejectedStatus)
        {
            if (startUtc.HasValue) txnQuery = txnQuery.Where(t => (t.RejectedAt ?? t.CreatedAt) >= startUtc.Value);
            if (endUtc.HasValue) txnQuery = txnQuery.Where(t => (t.RejectedAt ?? t.CreatedAt) <= endUtc.Value);
        }
        else if (isApprovedStatus)
        {
            if (startUtc.HasValue) txnQuery = txnQuery.Where(t => (t.ApprovedAt ?? t.CreatedAt) >= startUtc.Value);
            if (endUtc.HasValue) txnQuery = txnQuery.Where(t => (t.ApprovedAt ?? t.CreatedAt) <= endUtc.Value);
        }
        else
        {
            if (startUtc.HasValue) txnQuery = txnQuery.Where(t => t.CreatedAt >= startUtc.Value);
            if (endUtc.HasValue) txnQuery = txnQuery.Where(t => t.CreatedAt <= endUtc.Value);
        }

        var txnList = await txnQuery.ToListAsync(ct);
        foreach (var txn in txnList)
        {
            // Exclude booking-level supplier payments (individual entries) and mirror transactions
            // already accounted for under Payment Vouchers (Expenses), Supplier Settlements, or Party Transfer Journals.
            if (txn.ReferenceType == TransactionReferenceType.Transfer &&
                !string.IsNullOrWhiteSpace(txn.ReferenceId) &&
                txn.ReferenceId.StartsWith("TXSJRN", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (txn.TransactionType != FinancialTransactionType.Contra &&
                txn.ReferenceType.HasValue &&
                ExcludedTransactionReferenceTypes.Contains(txn.ReferenceType.Value))
            {
                continue;
            }

            // Approved view should only reflect Master Accountant approvals, not normal accountant auto-approvals.
            if (isApprovedStatus && (!txn.ApprovedBy.HasValue || !masterUserIds.Contains(txn.ApprovedBy.Value)))
            {
                continue;
            }

            string channel = txn.SourceBankId.HasValue && banksDict.TryGetValue(txn.SourceBankId.Value, out var bn) ? bn : (txn.SourceAccountId.HasValue && accountsDict.TryGetValue(txn.SourceAccountId.Value, out var an) ? an : txn.PaymentMethod.ToString());
            usersDict.TryGetValue(txn.CreatedBy, out var submitter);

            auditEntries.Add(new AuditRowItem
            {
                Date = isRejectedStatus ? (txn.RejectedAt ?? txn.CreatedAt) : (isApprovedStatus ? (txn.ApprovedAt ?? txn.CreatedAt) : txn.CreatedAt),
                Category = $"{txn.TransactionType.ToString().ToUpperInvariant()} TRANSACTION",
                DocumentNo = txn.DocumentNumber ?? $"TXN-{txn.Id}",
                Party = channel,
                Description = !string.IsNullOrWhiteSpace(txn.Description) ? txn.Description.Trim() : "—",
                Amount = txn.Amount,
                SubmittedBy = submitter ?? $"Staff #{txn.CreatedBy}",
                Status = txn.Status.ToString().ToUpperInvariant()
            });
        }

        // 4. Journals (Party Transfers)
        var jrnQuery = _dbContext.Journals.AsNoTracking();
        if (statusFilter == "pending") jrnQuery = jrnQuery.Where(j => j.Status == FinancialTransactionStatus.Pending);
        else if (isApprovedStatus) jrnQuery = jrnQuery.Where(j => j.Status == FinancialTransactionStatus.Approved);
        else if (isRejectedStatus) jrnQuery = jrnQuery.Where(j => j.Status == FinancialTransactionStatus.Rejected);

        if (startUtc.HasValue) jrnQuery = jrnQuery.Where(j => (j.ApprovedAt ?? j.CreatedAt) >= startUtc.Value);
        if (endUtc.HasValue) jrnQuery = jrnQuery.Where(j => (j.ApprovedAt ?? j.CreatedAt) <= endUtc.Value);

        string ResolveJournalParty(string partyType, long partyId) => partyType.ToLowerInvariant() switch
        {
            "agent" => agentsDict.TryGetValue(partyId, out var aName) ? aName : $"agent #{partyId}",
            "supplier" => suppliersDict.TryGetValue(partyId, out var sName) ? sName : $"supplier #{partyId}",
            "bank" => banksDict.TryGetValue(partyId, out var bName) ? bName : $"bank #{partyId}",
            "cash" => accountsDict.TryGetValue(partyId, out var cName) ? cName : $"cash #{partyId}",
            _ => $"{partyType} #{partyId}"
        };

        var jrnList = await jrnQuery.ToListAsync(ct);
        foreach (var jrn in jrnList)
        {
            string debitName = ResolveJournalParty(jrn.DebitPartyType, jrn.DebitPartyId);
            string creditName = ResolveJournalParty(jrn.CreditPartyType, jrn.CreditPartyId);
            string submitter = jrn.CreatedBy.HasValue && usersDict.TryGetValue(jrn.CreatedBy.Value, out var uName) ? uName : "System Staff";

            auditEntries.Add(new AuditRowItem
            {
                Date = jrn.ApprovedAt ?? jrn.CreatedAt,
                Category = "PARTY TRANSFER JOURNAL",
                DocumentNo = jrn.JournalNumber,
                Party = $"{debitName} → {creditName}",
                Description = !string.IsNullOrWhiteSpace(jrn.Note) ? jrn.Note.Trim() : (!string.IsNullOrWhiteSpace(jrn.GetCleanTransferReference()) ? jrn.GetCleanTransferReference()! : "—"),
                Amount = jrn.Amount,
                SubmittedBy = submitter,
                Status = jrn.Status.ToString().ToUpperInvariant()
            });
        }

        // 5. Purchase Returns
        var prQuery = _dbContext.PurchaseReturns.AsNoTracking();
        if (statusFilter == "pending") prQuery = prQuery.Where(p => p.Status == FinancialTransactionStatus.Pending);
        else if (isApprovedStatus) prQuery = prQuery.Where(p => p.Status == FinancialTransactionStatus.Approved);
        else if (isRejectedStatus) prQuery = prQuery.Where(p => p.Status == FinancialTransactionStatus.Rejected);

        if (isRejectedStatus)
        {
            if (startUtc.HasValue) prQuery = prQuery.Where(p => (p.RejectedAt ?? p.RequestedAt) >= startUtc.Value);
            if (endUtc.HasValue) prQuery = prQuery.Where(p => (p.RejectedAt ?? p.RequestedAt) <= endUtc.Value);
        }
        else
        {
            if (startUtc.HasValue) prQuery = prQuery.Where(p => (p.ApprovedAt ?? p.RequestedAt) >= startUtc.Value);
            if (endUtc.HasValue) prQuery = prQuery.Where(p => (p.ApprovedAt ?? p.RequestedAt) <= endUtc.Value);
        }

        var prList = await prQuery.ToListAsync(ct);
        foreach (var pr in prList)
        {
            suppliersDict.TryGetValue(pr.SupplierId, out var supName);
            usersDict.TryGetValue(pr.RequestedByUserId, out var submitter);

            auditEntries.Add(new AuditRowItem
            {
                Date = isRejectedStatus ? (pr.RejectedAt ?? pr.RequestedAt) : (pr.ApprovedAt ?? pr.RequestedAt),
                Category = "PURCHASE RETURN",
                DocumentNo = pr.DocumentNumber ?? $"PR-{pr.Id}",
                Party = supName ?? $"Supplier #{pr.SupplierId}",
                Description = !string.IsNullOrWhiteSpace(pr.Reason) ? pr.Reason.Trim() : (!string.IsNullOrWhiteSpace(pr.OriginalPurchaseReference) ? pr.OriginalPurchaseReference.Trim() : "—"),
                Amount = pr.Amount,
                SubmittedBy = submitter ?? $"Staff #{pr.RequestedByUserId}",
                Status = pr.Status.ToString().ToUpperInvariant()
            });
        }

        // 6. Sales Returns
        var srQuery = _dbContext.SalesReturns.AsNoTracking();
        if (statusFilter == "pending") srQuery = srQuery.Where(s => s.Status == FinancialTransactionStatus.Pending);
        else if (isApprovedStatus) srQuery = srQuery.Where(s => s.Status == FinancialTransactionStatus.Approved);
        else if (isRejectedStatus) srQuery = srQuery.Where(s => s.Status == FinancialTransactionStatus.Rejected);

        if (isRejectedStatus)
        {
            if (startUtc.HasValue) srQuery = srQuery.Where(s => (s.RejectedAt ?? s.RequestedAt) >= startUtc.Value);
            if (endUtc.HasValue) srQuery = srQuery.Where(s => (s.RejectedAt ?? s.RequestedAt) <= endUtc.Value);
        }
        else
        {
            if (startUtc.HasValue) srQuery = srQuery.Where(s => (s.ApprovedAt ?? s.RequestedAt) >= startUtc.Value);
            if (endUtc.HasValue) srQuery = srQuery.Where(s => (s.ApprovedAt ?? s.RequestedAt) <= endUtc.Value);
        }

        var srList = await srQuery.ToListAsync(ct);
        var srAgentNames = new Dictionary<long, string>();
        var srHeadNames = new Dictionary<long, string>();
        var srAgentIds = srList.Where(s => s.RecipientType == RecipientType.Agent && s.RecipientId > 0).Select(s => s.RecipientId).Distinct().ToList();
        if (srAgentIds.Any())
        {
            var srAgents = await _dbContext.Agents.AsNoTracking().Where(a => srAgentIds.Contains(a.Id)).Select(a => new { a.Id, a.FirstName, a.LastName }).ToListAsync(ct);
            foreach (var a in srAgents)
            {
                var name = $"{a.FirstName} {a.LastName}".Trim();
                if (!string.IsNullOrWhiteSpace(name)) srAgentNames[a.Id] = name;
            }
        }
        var srHeadIds = srList.Where(s => s.RecipientType == RecipientType.Head && s.RecipientId > 0).Select(s => s.RecipientId).Distinct().ToList();
        if (srHeadIds.Any() && _salesPortalClient != null)
        {
            try
            {
                using var headCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headCts.CancelAfter(TimeSpan.FromMilliseconds(3000));
                foreach (var hid in srHeadIds)
                {
                    try
                    {
                        var h = await _salesPortalClient.GetHeadByIdAsync(hid, headCts.Token);
                        var name = h != null ? $"{h.FirstName} {h.LastName}".Trim() : null;
                        if (!string.IsNullOrWhiteSpace(name)) srHeadNames[hid] = name!;
                    }
                    catch { }
                }
            }
            catch { }
        }

        foreach (var sr in srList)
        {
            usersDict.TryGetValue(sr.RequestedByUserId, out var submitter);
            string partyDisplay = $"{sr.RecipientType} #{sr.RecipientId}";
            if (sr.RecipientType == RecipientType.Agent && srAgentNames.TryGetValue(sr.RecipientId, out var agName))
            {
                partyDisplay = agName;
            }
            else if (sr.RecipientType == RecipientType.Head && srHeadNames.TryGetValue(sr.RecipientId, out var hdName))
            {
                partyDisplay = hdName;
            }

            auditEntries.Add(new AuditRowItem
            {
                Date = isRejectedStatus ? (sr.RejectedAt ?? sr.RequestedAt) : (sr.ApprovedAt ?? sr.RequestedAt),
                Category = "SALES RETURN",
                DocumentNo = sr.DocumentNumber ?? $"SR-{sr.Id}",
                Party = partyDisplay,
                Description = !string.IsNullOrWhiteSpace(sr.Reason) ? sr.Reason.Trim() : (!string.IsNullOrWhiteSpace(sr.OriginalSaleReference) ? sr.OriginalSaleReference.Trim() : "—"),
                Amount = sr.Amount,
                SubmittedBy = submitter ?? $"Staff #{sr.RequestedByUserId}",
                Status = sr.Status.ToString().ToUpperInvariant()
            });
        }

        // 7. Treasury Supplier Settlements (Wallet Deposits & Credit Settlements with no booking reference)
        var spQuery = _dbContext.SupplierPayments.AsNoTracking()
            .Where(s => string.IsNullOrEmpty(s.ExternalReference));
        if (statusFilter == "pending") spQuery = spQuery.Where(s => s.Status == FinancialTransactionStatus.Pending);
        else if (isApprovedStatus) spQuery = spQuery.Where(s => s.Status == FinancialTransactionStatus.Approved);
        else if (isRejectedStatus) spQuery = spQuery.Where(s => s.Status == FinancialTransactionStatus.Rejected);

        if (isRejectedStatus)
        {
            if (startUtc.HasValue) spQuery = spQuery.Where(s => (s.RejectedAt ?? s.RequestedAt) >= startUtc.Value);
            if (endUtc.HasValue) spQuery = spQuery.Where(s => (s.RejectedAt ?? s.RequestedAt) <= endUtc.Value);
        }
        else if (isApprovedStatus)
        {
            if (startUtc.HasValue) spQuery = spQuery.Where(s => (s.ApprovedAt ?? s.RequestedAt) >= startUtc.Value);
            if (endUtc.HasValue) spQuery = spQuery.Where(s => (s.ApprovedAt ?? s.RequestedAt) <= endUtc.Value);
        }
        else
        {
            if (startUtc.HasValue) spQuery = spQuery.Where(s => s.RequestedAt >= startUtc.Value);
            if (endUtc.HasValue) spQuery = spQuery.Where(s => s.RequestedAt <= endUtc.Value);
        }

        var spList = await spQuery.ToListAsync(ct);
        foreach (var sp in spList)
        {
            var svc = (sp.ServiceType ?? string.Empty).ToLowerInvariant();
            bool isTreasuryType = svc.Contains("credit") || svc.Contains("wallet") || svc.Contains("deposit");
            if (!isTreasuryType) continue;

            if (isApprovedStatus && (!sp.ApprovedByUserId.HasValue || !masterUserIds.Contains(sp.ApprovedByUserId.Value)))
            {
                continue;
            }

            string? supName = null;
            if (sp.SupplierId.HasValue) suppliersDict.TryGetValue(sp.SupplierId.Value, out supName);
            supName ??= !string.IsNullOrWhiteSpace(sp.SupplierName) ? sp.SupplierName : (sp.SupplierId.HasValue ? $"Supplier #{sp.SupplierId.Value}" : "Walk-In Supplier");
            usersDict.TryGetValue(sp.RequestedByUserId, out var submitter);

            auditEntries.Add(new AuditRowItem
            {
                Date = isRejectedStatus ? (sp.RejectedAt ?? sp.RequestedAt) : (isApprovedStatus ? (sp.ApprovedAt ?? sp.RequestedAt) : sp.RequestedAt),
                Category = svc.Contains("credit") ? "SUPPLIER CREDIT SETTLEMENT" : "SUPPLIER WALLET DEPOSIT",
                DocumentNo = sp.DocumentNumber ?? $"SP-{sp.Id}",
                Party = supName,
                Description = !string.IsNullOrWhiteSpace(sp.Description) ? sp.Description.Trim() : (!string.IsNullOrWhiteSpace(sp.ReferenceNumber) ? $"Ref: {sp.ReferenceNumber.Trim()}" : "—"),
                Amount = sp.Amount,
                SubmittedBy = submitter ?? $"Staff #{sp.RequestedByUserId}",
                Status = sp.Status.ToString().ToUpperInvariant()
            });
        }

        // Sort descending by date
        var sortedEntries = auditEntries.OrderByDescending(e => e.Date).ToList();

        decimal totalFinancialAmount = sortedEntries.Where(e => e.Amount.HasValue).Sum(e => e.Amount!.Value);

        bool includeStatusColumn = !isApprovedStatus && !isRejectedStatus;

        // Table Definition
        model.Table.Columns = new List<DocumentColumn>
        {
            new() { Header = "DATE", RelativeWidth = 1.05f, Alignment = ColumnAlignment.Center },
            new() { Header = "CATEGORY / TYPE", RelativeWidth = 1.55f, IsBold = true },
            new() { Header = "REF / DOC #", RelativeWidth = 1.25f, IsMonoFont = true },
            new() { Header = "PARTY / BENEFICIARY", RelativeWidth = 1.85f },
            new() { Header = "DESCRIPTION / NOTE", RelativeWidth = 2.35f },
            new() { Header = "AMOUNT (BHD)", RelativeWidth = 1.15f, Alignment = ColumnAlignment.Right, IsBold = true },
            new() { Header = "SUBMITTED BY", RelativeWidth = 1.25f }
        };
        if (includeStatusColumn)
        {
            model.Table.Columns.Add(new() { Header = "STATUS", RelativeWidth = 1.05f, Alignment = ColumnAlignment.Center });
        }

        foreach (var entry in sortedEntries)
        {
            var row = new List<string>
            {
                BahrainTime.ToBahrainTime(entry.Date).ToString("dd/MM/yyyy HH:mm"),
                entry.Category,
                entry.DocumentNo,
                entry.Party,
                entry.Description,
                entry.Amount.HasValue ? entry.Amount.Value.ToString("0.000") : "—",
                entry.SubmittedBy
            };

            if (includeStatusColumn)
            {
                string displayStatus = entry.Status switch
                {
                    "PENDINGAPPROVAL" => "PENDING",
                    "PENDING" => "PENDING",
                    "APPROVED" => "APPROVED",
                    "POSTED" => "POSTED",
                    "REJECTED" => "REJECTED",
                    _ => entry.Status
                };
                row.Add(displayStatus);
            }

            model.Table.Rows.Add(row);
        }

        model.Table.TotalRow = new List<string>
        {
            "SUMMARY",
            $"{sortedEntries.Count} Record(s)",
            "Total Movements",
            "—",
            "—",
            $"{totalFinancialAmount:0.000}",
            "—"
        };
        if (includeStatusColumn)
        {
            model.Table.TotalRow.Add("—");
        }

        return model;
    }

    private class AuditRowItem
    {
        public DateTime Date { get; set; }
        public string Category { get; set; } = string.Empty;
        public string DocumentNo { get; set; } = string.Empty;
        public string Party { get; set; } = string.Empty;
        public string Description { get; set; } = "—";
        public decimal? Amount { get; set; }
        public string SubmittedBy { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
    }
}
