using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Agents;
using TexasAccountsPortal.Contracts.PendingApprovals;
using TexasAccountsPortal.Contracts.Suppliers;
using TexasAccountsPortal.Contracts.Banks;
using TexasAccountsPortal.Contracts.Accounts;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;

namespace TexasAccountsPortal.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/pending-approvals")]
    public class PendingApprovalsController : ApiControllerBase
    {
        private readonly IAccountsDbContext _dbContext;

        public PendingApprovalsController(IAccountsDbContext dbContext)
        {
            _dbContext = dbContext;
        }

        // ── GET /api/pending-approvals ──────────────────────────────────────
        // Any accountant can view:
        //   - Master accountants see ALL pending items.
        //   - Normal accountants see only their own submissions.
        // Optional query params: ?entityType=agent&status=pending
        [HttpGet]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<IEnumerable<PendingApprovalResponse>>> GetPending(
            [FromQuery] string? entityType = null,
            [FromQuery] string? status = "pending",
            [FromQuery] DateTime? startDate = null,
            [FromQuery] DateTime? endDate = null,
            [FromQuery] int? page = null,
            [FromQuery] int? pageSize = null)
        {
            var userId = GetCurrentUserId();

            // Determine if master accountant by checking role claim
            var roleClaim = User.FindFirst("UserType")?.Value
                         ?? User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value
                         ?? string.Empty;
            var isMaster = roleClaim.Replace(" ", "_").Equals("master_accountant", StringComparison.OrdinalIgnoreCase);

            var query = _dbContext.PendingApprovals.AsNoTracking();

            // Role filter
            if (!isMaster)
                query = query.Where(p => p.SubmittedByUserId == userId);

            // Optional entity type filter
            if (!string.IsNullOrWhiteSpace(entityType) && !entityType.Equals("all", StringComparison.OrdinalIgnoreCase))
                query = query.Where(p => p.EntityType == entityType.ToLower());

            // Status filter (default: pending; pass "all" or specific status)
            var normalizedStatus = status?.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(normalizedStatus) && normalizedStatus != "all")
                query = query.Where(p => p.Status == normalizedStatus);

            var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
            if (startUtc.HasValue)
            {
                query = normalizedStatus == "approved" || normalizedStatus == "rejected"
                    ? query.Where(p => (p.ReviewedAt ?? p.SubmittedAt) >= startUtc.Value)
                    : query.Where(p => p.SubmittedAt >= startUtc.Value);
            }

            if (endUtc.HasValue)
            {
                query = normalizedStatus == "approved" || normalizedStatus == "rejected"
                    ? query.Where(p => (p.ReviewedAt ?? p.SubmittedAt) <= endUtc.Value)
                    : query.Where(p => p.SubmittedAt <= endUtc.Value);
            }

            IQueryable<PendingApproval> ordered = query.OrderByDescending(p => p.SubmittedAt);
            if (page.HasValue || pageSize.HasValue)
            {
                var safePage = Math.Max(1, page ?? 1);
                var safePageSize = Math.Clamp(pageSize ?? 100, 1, 1000);
                ordered = ordered.Skip((safePage - 1) * safePageSize).Take(safePageSize);
            }

            var items = await ordered
                .Select(p => new PendingApprovalResponse(
                    p.Id,
                    p.EntityType,
                    p.PayloadJson,
                    p.SubmittedByName,
                    p.SubmittedByUserId,
                    p.SubmittedAt,
                    p.Status,
                    p.ReviewedByName,
                    p.ReviewedAt))
                .ToListAsync();

            return Ok(items);
        }

        [HttpGet("summary")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<PendingApprovalsSummaryResponse>> GetSummary(CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            var roleClaim = User.FindFirst("UserType")?.Value
                         ?? User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value
                         ?? string.Empty;
            var isMaster = roleClaim.Replace(" ", "_").Equals("master_accountant", StringComparison.OrdinalIgnoreCase);

            var approvalsQuery = _dbContext.PendingApprovals
                .AsNoTracking()
                .Where(p => p.Status == "pending");
            if (!isMaster)
            {
                approvalsQuery = approvalsQuery.Where(p => p.SubmittedByUserId == userId);
            }

            var approvals = await approvalsQuery.CountAsync(ct);

            var expenses = await _dbContext.Expenses
                .AsNoTracking()
                .Where(e => e.Status == ExpenseStatus.PendingApproval
                    && (e.CorrelationId == null || !e.CorrelationId.StartsWith("SalaryPayout_"))
                    && !_dbContext.ExpenseHeaders.Any(h =>
                        h.Id == e.ExpenseCategoryId
                        && (h.Category == "Contra" || h.Name == "Internal Contra Transfer" || h.Name == "Staff Salary")))
                .CountAsync(ct);

            var excludedRefs = TransactionReferenceTypeParser.ExcludedTreasuryReferenceTypes;
            var transactions = await _dbContext.Transactions
                .AsNoTracking()
                .Where(t => t.Status == FinancialTransactionStatus.Pending
                    && (t.TransactionType == FinancialTransactionType.Contra
                        || (t.TransactionType == FinancialTransactionType.Outgoing
                            && (t.ReferenceType == null || !excludedRefs.Contains(t.ReferenceType)))))
                .CountAsync(ct);

            var journals = await _dbContext.Journals
                .AsNoTracking()
                .CountAsync(j => j.Status == FinancialTransactionStatus.Pending, ct);

            var purchaseReturns = await _dbContext.PurchaseReturns
                .AsNoTracking()
                .CountAsync(p => p.Status == FinancialTransactionStatus.Pending, ct);

            var salesReturns = await _dbContext.SalesReturns
                .AsNoTracking()
                .CountAsync(s => s.Status == FinancialTransactionStatus.Pending, ct);

            var supplierSettlements = await _dbContext.SupplierPayments
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Pending
                    && (p.ExternalReference == null || p.ExternalReference == "")
                    && p.ServiceType != null
                    && (p.ServiceType.ToLower().Contains("credit")
                        || p.ServiceType.ToLower().Contains("wallet")
                        || p.ServiceType.ToLower().Contains("deposit")))
                .CountAsync(ct);

            var salaryPayouts = await _dbContext.SalaryPayments
                .AsNoTracking()
                .CountAsync(p => p.Status == "PendingAccount" || p.Status == "Pending", ct);

            var dealCancellations = await _dbContext.DealCancellationRequests
                .AsNoTracking()
                .CountAsync(d => d.Status == "Pending", ct);

            var supplierPaymentCancellations = await _dbContext.SupplierPaymentCancellationRequests
                .AsNoTracking()
                .CountAsync(c => c.Status == "Pending", ct);

            var headDiscounts = await _dbContext.HeadDiscounts
                .AsNoTracking()
                .CountAsync(d => d.Status == FinancialTransactionStatus.Pending, ct);

            var total = approvals + expenses + transactions + journals + purchaseReturns + salesReturns + supplierSettlements + salaryPayouts + dealCancellations + supplierPaymentCancellations + headDiscounts;
            return Ok(new PendingApprovalsSummaryResponse(
                approvals,
                expenses,
                transactions,
                journals,
                purchaseReturns,
                salesReturns,
                supplierSettlements,
                salaryPayouts,
                dealCancellations,
                total,
                supplierPaymentCancellations,
                headDiscounts));
        }

        [HttpGet("{id:long}")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<PendingApprovalResponse>> GetById(long id, CancellationToken ct = default)
        {
            var item = await _dbContext.PendingApprovals
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == id, ct);

            if (item == null)
            {
                return NotFound(new { Message = $"Pending approval request #{id} not found." });
            }

            var userId = GetCurrentUserId();
            var roleClaim = User.FindFirst("UserType")?.Value
                         ?? User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value
                         ?? string.Empty;
            var isMaster = roleClaim.Replace(" ", "_").Equals("master_accountant", StringComparison.OrdinalIgnoreCase);

            if (!isMaster && item.SubmittedByUserId != userId)
            {
                return Forbid();
            }

            return Ok(new PendingApprovalResponse(
                item.Id,
                item.EntityType,
                item.PayloadJson,
                item.SubmittedByName,
                item.SubmittedByUserId,
                item.SubmittedAt,
                item.Status,
                item.ReviewedByName,
                item.ReviewedAt));
        }

        // ── POST /api/pending-approvals ──────────────────────────────────────
        // Any accountant submits a pending request.
        [HttpPost]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<PendingApprovalResponse>> Submit(
            [FromBody] SubmitPendingApprovalRequest request)
        {
            var entityType = request.EntityType?.ToLower();
            var allowedTypes = new[] { "agent", "supplier", "bank", "account", "payment_header", "account_category", "expense_header" };
            if (!allowedTypes.Contains(entityType))
                return BadRequest(new { Message = "EntityType must be 'agent', 'supplier', 'bank', 'account' or 'payment_header'." });

            if (string.IsNullOrWhiteSpace(request.PayloadJson))
                return BadRequest(new { Message = "PayloadJson is required." });

            var submitterName = !string.IsNullOrWhiteSpace(request.SubmittedByName)
                ? request.SubmittedByName
                : (User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value ?? GetCurrentUserEmail());

            var pending = new PendingApproval
            {
                DocumentNumber = $"PA-{Guid.NewGuid().ToString("N")[..8].ToUpper()}",
                EntityType = entityType,
                PayloadJson = request.PayloadJson,
                SubmittedByUserId = GetCurrentUserId(),
                SubmittedByName = submitterName,
                SubmittedAt = DateTime.UtcNow,
                Status = "pending"
            };

            _dbContext.Add(pending);
            await _dbContext.SaveChangesAsync(default);

            return Ok(new PendingApprovalResponse(
                pending.Id,
                pending.EntityType,
                pending.PayloadJson,
                pending.SubmittedByName,
                pending.SubmittedByUserId,
                pending.SubmittedAt,
                pending.Status,
                pending.ReviewedByName,
                pending.ReviewedAt));
        }

        // ── POST /api/pending-approvals/{id}/approve ──────────────────────────
        // Master accountant approves: creates the actual record.
        [HttpPost("{id}/approve")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> Approve(long id)
        {
            var pending = await _dbContext.FindAsync<PendingApproval>(new object[] { id }, default);
            if (pending == null)
                return NotFound(new { Message = "Pending request not found." });

            if (pending.Status != "pending")
                return Conflict(new { Message = $"Request is already {pending.Status}." });

            var reviewerName = User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
                            ?? GetCurrentUserEmail();

            if (pending.EntityType == "agent")
            {
                var agentPayload = JsonSerializer.Deserialize<CreateAgentRequest>(
                    pending.PayloadJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (agentPayload == null)
                    return BadRequest(new { Message = "Invalid agent payload in pending request." });

                var agent = new Agent
                {
                    FirstName = agentPayload.FirstName.Trim(),
                    LastName = string.IsNullOrWhiteSpace(agentPayload.LastName) ? string.Empty : agentPayload.LastName.Trim(),
                    SalesmanId = agentPayload.SalesmanId,
                    PhoneNo = agentPayload.PhoneNo,
                    EmailId = agentPayload.EmailId,
                    Nationality = agentPayload.Nationality,
                    Address = agentPayload.Address,
                    IsVerified = true
                };
                _dbContext.Add(agent);
            }
            else if (pending.EntityType == "supplier")
            {
                var supplierPayload = JsonSerializer.Deserialize<CreateSupplierRequest>(
                    pending.PayloadJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (supplierPayload == null)
                    return BadRequest(new { Message = "Invalid supplier payload in pending request." });

                var dup = await _dbContext.Suppliers.AnyAsync(s => s.Code == supplierPayload.Code);
                if (dup)
                    return Conflict(new { Message = "A supplier with this code already exists." });

                var supplier = new Supplier
                {
                    Name = supplierPayload.Name,
                    Code = supplierPayload.Code,
                    Categories = supplierPayload.Categories ?? new System.Collections.Generic.List<string>(),
                    IsVerified = true
                };
                if (supplierPayload.Wallet != 0m)
                {
                    supplier.SetInitialWallet(supplierPayload.Wallet);
                }
                _dbContext.Add(supplier);
            }
            else if (pending.EntityType == "bank")
            {
                var bankPayload = JsonSerializer.Deserialize<CreateBankRequest>(
                    pending.PayloadJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (bankPayload == null)
                    return BadRequest(new { Message = "Invalid bank payload in pending request." });

                var dup = await _dbContext.Banks.AnyAsync(b => b.AccountNumber == bankPayload.AccountNumber);
                if (dup)
                    return Conflict(new { Message = "A bank with this account number already exists." });

                var bank = new Bank
                {
                    BankName = bankPayload.BankName,
                    AccountNumber = bankPayload.AccountNumber,
                    CreatedBy = pending.SubmittedByUserId
                };
                bank.InitializeBalance(bankPayload.OpeningBalance);
                _dbContext.Add(bank);
            }
            else if (pending.EntityType == "account")
            {
                var accountPayload = JsonSerializer.Deserialize<CreateAccountRequest>(
                    pending.PayloadJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (accountPayload == null)
                    return BadRequest(new { Message = "Invalid account payload in pending request." });

                if (!Enum.TryParse<AccountType>(accountPayload.Type, true, out var accType))
                    return BadRequest(new { Message = $"Invalid account type: {accountPayload.Type}." });

                if (!Enum.TryParse<LedgerType>(accountPayload.LedgerType, true, out var ledType))
                    return BadRequest(new { Message = $"Invalid ledger type: {accountPayload.LedgerType}." });

                var account = new Account
                {
                    Name = accountPayload.Name,
                    Type = accType,
                    LedgerType = ledType,
                    BankId = accountPayload.BankId,
                    CreatedBy = pending.SubmittedByUserId
                };
                account.InitializeBalance(accountPayload.OpeningBalance);
                _dbContext.Add(account);
            }
            else if (pending.EntityType == "payment_header" || pending.EntityType == "account_category" || pending.EntityType == "expense_header")
            {
                var headerPayload = JsonSerializer.Deserialize<TexasAccountsPortal.Contracts.Expenses.CreateExpenseHeaderRequest>(
                    pending.PayloadJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (headerPayload == null)
                    return BadRequest(new { Message = "Invalid payment header payload in pending request." });

                var dup = await _dbContext.ExpenseHeaders.AnyAsync(h => h.Name.ToLower() == headerPayload.Name.ToLower());
                if (dup)
                    return Conflict(new { Message = $"An expense category header with name '{headerPayload.Name}' already exists." });

                var header = new ExpenseHeader
                {
                    Name = headerPayload.Name,
                    Category = headerPayload.Category ?? "Expenses",
                    Description = headerPayload.Description,
                    CreatedBy = pending.SubmittedByUserId,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                _dbContext.Add(header);
                await _dbContext.SaveChangesAsync(default);

                if (string.Equals(header.Category, "Liability", StringComparison.OrdinalIgnoreCase) && headerPayload.PayableSetup != null)
                {
                    TexasAccountsPortal.Infrastructure.Services.LiabilityPayableGuardHelper.AttachInitialSchedule(
                        _dbContext,
                        header.Id,
                        headerPayload.PayableSetup,
                        pending.SubmittedByUserId,
                        "Initial due configured on header approval");
                }
            }
            else
            {
                return BadRequest(new { Message = $"Unsupported entity type '{pending.EntityType}'." });
            }

            // Mark as approved
            pending.Status = "approved";
            pending.ReviewedByName = reviewerName;
            pending.ReviewedAt = DateTime.UtcNow;

            // Audit
            _dbContext.Add(new AuditLog
            {
                ActorUserId = GetCurrentUserId(),
                Action = $"PendingApproval Approved ({pending.EntityType})",
                EntityType = "PendingApproval",
                EntityId = pending.Id.ToString(),
                NewState = pending.PayloadJson,
                CorrelationId = Guid.NewGuid().ToString()
            });

            await _dbContext.SaveChangesAsync(default);
            return NoContent();
        }

        // ── POST /api/pending-approvals/{id}/reject ─────────────────────────
        // Master accountant rejects: marks the request as rejected.
        [HttpPost("{id}/reject")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> Reject(long id)
        {
            var pending = await _dbContext.FindAsync<PendingApproval>(new object[] { id }, default);
            if (pending == null)
                return NotFound(new { Message = "Pending request not found." });

            if (pending.Status != "pending")
                return Conflict(new { Message = $"Request is already {pending.Status}." });

            var reviewerName = User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
                            ?? GetCurrentUserEmail();

            pending.Status = "rejected";
            pending.ReviewedByName = reviewerName;
            pending.ReviewedAt = DateTime.UtcNow;

            _dbContext.Add(new AuditLog
            {
                ActorUserId = GetCurrentUserId(),
                Action = $"PendingApproval Rejected ({pending.EntityType})",
                EntityType = "PendingApproval",
                EntityId = pending.Id.ToString(),
                CorrelationId = Guid.NewGuid().ToString()
            });

            await _dbContext.SaveChangesAsync(default);
            return NoContent();
        }
    }
}

