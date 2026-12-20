using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Expenses;
using TexasAccountsPortal.Contracts.OutstandingPayables;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class OutstandingPayablesService : IOutstandingPayablesService
    {
        private readonly IAccountsDbContext _db;
        private readonly IExpenseService _expenseService;

        public OutstandingPayablesService(IAccountsDbContext db, IExpenseService expenseService)
        {
            _db = db;
            _expenseService = expenseService;
        }

        public async Task<OutstandingPayablesOverviewResponse> GetOverviewAsync(
            string? type = null,
            string? status = null,
            string? search = null,
            bool includeSettled = true,
            CancellationToken cancellationToken = default)
        {
            var liabilityHeaders = await _db.ExpenseHeaders
                .AsNoTracking()
                .Where(h => h.Category != null && h.Category.ToLower() == "liability")
                .OrderBy(h => h.Name)
                .ToListAsync(cancellationToken);

            var headerIds = liabilityHeaders.Select(h => h.Id).ToList();

            var profiles = headerIds.Count > 0
                ? await _db.OutstandingPayableProfiles
                    .AsNoTracking()
                    .Where(p => headerIds.Contains(p.ExpenseHeaderId))
                    .ToDictionaryAsync(p => p.ExpenseHeaderId, cancellationToken)
                : new Dictionary<long, OutstandingPayableProfile>();

            var expenseAggregates = headerIds.Count > 0
                ? await _db.Expenses
                    .AsNoTracking()
                    .Where(e => headerIds.Contains(e.ExpenseCategoryId))
                    .GroupBy(e => e.ExpenseCategoryId)
                    .Select(g => new ExpenseAggregateRow(
                        g.Key,
                        g.Where(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted).Sum(e => e.Amount),
                        g.Where(e => e.Status == ExpenseStatus.PendingApproval).Sum(e => e.Amount),
                        g.Count(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted),
                        g.Where(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted).Max(e => (DateTime?)e.ExpenseDate)
                    ))
                    .ToDictionaryAsync(x => x.ExpenseCategoryId, cancellationToken)
                : new Dictionary<long, ExpenseAggregateRow>();

            var bahrainToday = BahrainTime.Today;
            var allItems = liabilityHeaders
                .Select(h => BuildItemResponse(
                    h,
                    profiles.GetValueOrDefault(h.Id),
                    expenseAggregates.GetValueOrDefault(h.Id),
                    bahrainToday))
                .ToList();

            var summary = new OutstandingPayablesSummaryResponse(
                TotalPartiesCount: allItems.Count,
                ActiveCount: allItems.Count(x => x.Status is "Active" or "Partially Paid"),
                OverdueCount: allItems.Count(x => x.Status == "Overdue"),
                SettledCount: allItems.Count(x => x.Status == "Settled"),
                DueNotSetCount: allItems.Count(x => x.Status == "Due Not Set"),
                TotalDue: allItems.Sum(x => x.TotalDueAmount),
                TotalPaid: allItems.Sum(x => x.TotalPaidAmount),
                TotalPendingApproval: allItems.Sum(x => x.PendingAmount),
                TotalBalanceLeft: allItems.Where(x => x.BalanceLeft > 0m).Sum(x => x.BalanceLeft)
            );

            IEnumerable<OutstandingPayableItemResponse> filtered = allItems;

            if (!includeSettled)
            {
                filtered = filtered.Where(x => x.Status != "Settled");
            }

            if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "all", StringComparison.OrdinalIgnoreCase))
            {
                var normType = LiabilityPayableGuardHelper.NormalizePayableType(type);
                filtered = filtered.Where(x => string.Equals(x.PayableType, normType, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            {
                var targetStatus = status.Trim().ToLowerInvariant().Replace("_", " ");
                filtered = filtered.Where(x => x.Status.ToLowerInvariant() == targetStatus);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLowerInvariant();
                filtered = filtered.Where(x =>
                    x.PartyName.ToLowerInvariant().Contains(term) ||
                    x.PayableType.ToLowerInvariant().Contains(term) ||
                    (!string.IsNullOrWhiteSpace(x.HeaderDescription) && x.HeaderDescription.ToLowerInvariant().Contains(term)) ||
                    (!string.IsNullOrWhiteSpace(x.Notes) && x.Notes.ToLowerInvariant().Contains(term)));
            }

            var ordered = filtered
                .OrderByDescending(x => x.Status == "Overdue")
                .ThenByDescending(x => x.BalanceLeft)
                .ThenBy(x => x.PartyName)
                .ToList();

            return new OutstandingPayablesOverviewResponse(summary, ordered);
        }

        public async Task<OutstandingPayableDetailResponse?> GetDetailAsync(
            long expenseHeaderId,
            CancellationToken cancellationToken = default)
        {
            var header = await RequireLiabilityHeaderAsync(expenseHeaderId, allowNullReturn: true, cancellationToken);
            if (header == null) return null;

            var profile = await _db.OutstandingPayableProfiles
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.ExpenseHeaderId == expenseHeaderId, cancellationToken);

            var expenses = await _db.Expenses
                .AsNoTracking()
                .Where(e => e.ExpenseCategoryId == expenseHeaderId)
                .OrderByDescending(e => e.ExpenseDate)
                .ThenByDescending(e => e.Id)
                .ToListAsync(cancellationToken);

            var agg = new ExpenseAggregateRow(
                expenseHeaderId,
                expenses.Where(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted).Sum(e => e.Amount),
                expenses.Where(e => e.Status == ExpenseStatus.PendingApproval).Sum(e => e.Amount),
                expenses.Count(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted),
                expenses.Where(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted).Select(e => (DateTime?)e.ExpenseDate).DefaultIfEmpty(null).Max()
            );

            var payableItem = BuildItemResponse(header, profile, agg, BahrainTime.Today);

            var adjustmentsRaw = await _db.OutstandingPayableAdjustments
                .AsNoTracking()
                .Where(a => a.ExpenseHeaderId == expenseHeaderId)
                .OrderByDescending(a => a.CreatedAt)
                .ThenByDescending(a => a.Id)
                .ToListAsync(cancellationToken);

            var userIds = adjustmentsRaw.Select(a => a.CreatedBy).Distinct().ToList();
            var userMap = userIds.Count > 0
                ? await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken)
                : new Dictionary<long, string>();

            var adjustments = adjustmentsRaw.Select(a => new OutstandingPayableAdjustmentItem(
                a.Id,
                a.AdjustmentType,
                a.PreviousDueAmount,
                a.NewDueAmount,
                a.DeltaAmount,
                a.Reason,
                a.CreatedBy,
                userMap.TryGetValue(a.CreatedBy, out var uName) && !string.IsNullOrWhiteSpace(uName) ? uName : $"User #{a.CreatedBy}",
                a.CreatedAt
            )).ToList();

            var accIds = expenses.Where(e => e.SourceAccountId.HasValue).Select(e => e.SourceAccountId!.Value).Distinct().ToList();
            var bankIds = expenses.Where(e => e.SourceBankId.HasValue).Select(e => e.SourceBankId!.Value).Distinct().ToList();

            var accountMap = accIds.Count > 0
                ? await _db.Accounts.AsNoTracking().Where(a => accIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, cancellationToken)
                : new Dictionary<long, string>();
            var bankMap = bankIds.Count > 0
                ? await _db.Banks.AsNoTracking().Where(b => bankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.BankName, cancellationToken)
                : new Dictionary<long, string>();

            var paymentItems = expenses.Select(e => new OutstandingPayablePaymentItem(
                ExpenseId: e.Id,
                ExpenseNumber: e.ExpenseNumber,
                Amount: e.Amount,
                PaymentMethod: e.PaymentMethod.ToString().ToLowerInvariant(),
                SourceAccountId: e.SourceAccountId,
                SourceAccountName: e.SourceAccountId.HasValue ? accountMap.GetValueOrDefault(e.SourceAccountId.Value) : null,
                SourceBankId: e.SourceBankId,
                SourceBankName: e.SourceBankId.HasValue ? bankMap.GetValueOrDefault(e.SourceBankId.Value) : null,
                ExpenseDate: e.ExpenseDate,
                Status: e.Status.ToString().ToLowerInvariant(),
                Description: e.Description,
                Notes: e.Notes,
                CreatedAt: e.CreatedAt
            )).ToList();

            return new OutstandingPayableDetailResponse(payableItem, adjustments, paymentItems);
        }

        public async Task<OutstandingPayableItemResponse> UpsertProfileAsync(
            long expenseHeaderId,
            UpsertOutstandingPayableRequest request,
            long actorUserId,
            CancellationToken cancellationToken = default)
        {
            if (request.TotalDueAmount < 0m)
                throw new ArgumentException("Total due amount cannot be negative.");
            if (request.OpeningPaidAmount < 0m)
                throw new ArgumentException("Opening paid amount cannot be negative.");
            if (request.InstallmentAmount.HasValue && request.InstallmentAmount.Value < 0m)
                throw new ArgumentException("Installment amount cannot be negative.");

            var header = (await RequireLiabilityHeaderAsync(expenseHeaderId, allowNullReturn: false, cancellationToken))!;
            var profile = await _db.OutstandingPayableProfiles
                .FirstOrDefaultAsync(p => p.ExpenseHeaderId == expenseHeaderId, cancellationToken);

            var now = DateTime.UtcNow;
            var prevDue = profile?.TotalDueAmount ?? 0m;
            var cleanDue = Math.Round(request.TotalDueAmount, 3, MidpointRounding.AwayFromZero);
            var cleanOpeningPaid = Math.Round(request.OpeningPaidAmount, 3, MidpointRounding.AwayFromZero);
            var cleanInstallment = request.InstallmentAmount.HasValue
                ? Math.Round(request.InstallmentAmount.Value, 3, MidpointRounding.AwayFromZero)
                : (decimal?)null;

            if (profile == null)
            {
                profile = new OutstandingPayableProfile
                {
                    ExpenseHeaderId = expenseHeaderId,
                    PayableType = LiabilityPayableGuardHelper.NormalizePayableType(request.PayableType),
                    TotalDueAmount = cleanDue,
                    OpeningPaidAmount = cleanOpeningPaid,
                    InstallmentAmount = cleanInstallment,
                    NextDueDate = request.NextDueDate?.Date,
                    Frequency = LiabilityPayableGuardHelper.NormalizeFrequency(request.Frequency),
                    IsPaused = request.IsPaused,
                    Notes = request.Notes?.Trim(),
                    CreatedBy = actorUserId,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                _db.Add(profile);

                if (cleanDue > 0m || cleanOpeningPaid > 0m)
                {
                    _db.Add(new OutstandingPayableAdjustment
                    {
                        ExpenseHeaderId = expenseHeaderId,
                        AdjustmentType = "InitialDue",
                        PreviousDueAmount = 0m,
                        NewDueAmount = cleanDue,
                        DeltaAmount = cleanDue,
                        Reason = string.IsNullOrWhiteSpace(request.Reason)
                            ? (cleanOpeningPaid > 0m ? $"Initial due set with opening paid {cleanOpeningPaid:N3} BHD" : "Initial due amount configured")
                            : request.Reason.Trim(),
                        CreatedBy = actorUserId,
                        CreatedAt = now
                    });
                }
            }
            else
            {
                profile.PayableType = LiabilityPayableGuardHelper.NormalizePayableType(request.PayableType);
                profile.TotalDueAmount = cleanDue;
                profile.OpeningPaidAmount = cleanOpeningPaid;
                profile.InstallmentAmount = cleanInstallment;
                profile.NextDueDate = request.NextDueDate?.Date;
                profile.Frequency = LiabilityPayableGuardHelper.NormalizeFrequency(request.Frequency);
                profile.IsPaused = request.IsPaused;
                profile.Notes = request.Notes?.Trim();
                profile.UpdatedAt = now;

                if (Math.Abs(cleanDue - prevDue) >= 0.0005m)
                {
                    var delta = cleanDue - prevDue;
                    _db.Add(new OutstandingPayableAdjustment
                    {
                        ExpenseHeaderId = expenseHeaderId,
                        AdjustmentType = prevDue == 0m ? "InitialDue" : (delta > 0m ? "IncreaseDue" : "DecreaseDue"),
                        PreviousDueAmount = prevDue,
                        NewDueAmount = cleanDue,
                        DeltaAmount = delta,
                        Reason = string.IsNullOrWhiteSpace(request.Reason) ? "Payable schedule updated" : request.Reason.Trim(),
                        CreatedBy = actorUserId,
                        CreatedAt = now
                    });
                }
            }

            await _db.SaveChangesAsync(cancellationToken);

            var agg = await LoadSingleExpenseAggregateAsync(expenseHeaderId, cancellationToken);
            return BuildItemResponse(header, profile, agg, BahrainTime.Today);
        }

        public async Task<OutstandingPayableItemResponse> AdjustDueAsync(
            long expenseHeaderId,
            AdjustOutstandingPayableDueRequest request,
            long actorUserId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(request.Reason))
                throw new ArgumentException("Adjustment reason is required.");

            var mode = (request.AdjustmentMode ?? string.Empty).Trim().ToLowerInvariant();
            if (mode is "increase" or "decrease")
            {
                if (request.Amount <= 0m)
                    throw new ArgumentException("Adjustment amount must be greater than zero.");
            }
            else if (mode is "set_due" or "set_balance_left")
            {
                if (request.Amount < 0m)
                    throw new ArgumentException("Target amount cannot be negative.");
            }
            else
            {
                throw new ArgumentException($"Unsupported adjustment mode '{request.AdjustmentMode}'.");
            }

            var header = (await RequireLiabilityHeaderAsync(expenseHeaderId, allowNullReturn: false, cancellationToken))!;
            var profile = await _db.OutstandingPayableProfiles
                .FirstOrDefaultAsync(p => p.ExpenseHeaderId == expenseHeaderId, cancellationToken);

            var agg = await LoadSingleExpenseAggregateAsync(expenseHeaderId, cancellationToken);
            var now = DateTime.UtcNow;

            if (profile == null)
            {
                profile = new OutstandingPayableProfile
                {
                    ExpenseHeaderId = expenseHeaderId,
                    PayableType = "Other",
                    TotalDueAmount = 0m,
                    OpeningPaidAmount = 0m,
                    Frequency = "OneTime",
                    CreatedBy = actorUserId,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                _db.Add(profile);
            }

            var prevDue = profile.TotalDueAmount;
            var totalPaid = profile.OpeningPaidAmount + (agg?.PaidViaTreasury ?? 0m);
            decimal newDue;
            string adjType;

            switch (mode)
            {
                case "increase":
                    newDue = prevDue + request.Amount;
                    adjType = "IncreaseDue";
                    break;
                case "decrease":
                    newDue = Math.Max(0m, prevDue - request.Amount);
                    adjType = "DecreaseDue";
                    break;
                case "set_due":
                    newDue = request.Amount;
                    adjType = prevDue == 0m ? "InitialDue" : "SetDue";
                    break;
                case "set_balance_left":
                    newDue = totalPaid + request.Amount;
                    adjType = "SetBalanceLeft";
                    break;
                default:
                    throw new ArgumentException($"Unsupported adjustment mode '{request.AdjustmentMode}'.");
            }

            newDue = Math.Round(newDue, 3, MidpointRounding.AwayFromZero);
            profile.TotalDueAmount = newDue;
            profile.UpdatedAt = now;

            _db.Add(new OutstandingPayableAdjustment
            {
                ExpenseHeaderId = expenseHeaderId,
                AdjustmentType = adjType,
                PreviousDueAmount = prevDue,
                NewDueAmount = newDue,
                DeltaAmount = newDue - prevDue,
                Reason = request.Reason.Trim(),
                CreatedBy = actorUserId,
                CreatedAt = now
            });

            await _db.SaveChangesAsync(cancellationToken);

            return BuildItemResponse(header, profile, agg, BahrainTime.Today);
        }

        public async Task<ExpenseResponse> RecordPaymentAsync(
            long expenseHeaderId,
            PayOutstandingPayableRequest request,
            long actorUserId,
            string correlationId,
            CancellationToken cancellationToken = default)
        {
            var header = (await RequireLiabilityHeaderAsync(expenseHeaderId, allowNullReturn: false, cancellationToken))!;
            var desc = string.IsNullOrWhiteSpace(request.Description)
                ? $"Liability Settlement — {header.Name}"
                : request.Description.Trim();

            var expenseRequest = new CreateExpenseRequest(
                ExpenseCategoryId: expenseHeaderId,
                Amount: request.Amount,
                Description: desc,
                PaymentMethod: request.PaymentMethod,
                SourceAccountId: request.SourceAccountId,
                SourceBankId: request.SourceBankId,
                Notes: request.Notes,
                ExpenseDate: request.ExpenseDate
            );

            return await _expenseService.CreateExpenseAsync(expenseRequest, actorUserId, correlationId, cancellationToken);
        }

        private async Task<ExpenseHeader?> RequireLiabilityHeaderAsync(
            long expenseHeaderId,
            bool allowNullReturn,
            CancellationToken ct)
        {
            var header = await _db.ExpenseHeaders
                .AsNoTracking()
                .FirstOrDefaultAsync(h => h.Id == expenseHeaderId, ct);

            if (header == null)
            {
                if (allowNullReturn) return null;
                throw new KeyNotFoundException($"Liability category header #{expenseHeaderId} not found.");
            }

            if (!string.Equals(header.Category, "Liability", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Category '{header.Name}' belongs to '{header.Category}', not 'Liability'.");
            }

            return header;
        }

        private async Task<ExpenseAggregateRow?> LoadSingleExpenseAggregateAsync(long expenseHeaderId, CancellationToken ct)
        {
            return await _db.Expenses
                .AsNoTracking()
                .Where(e => e.ExpenseCategoryId == expenseHeaderId)
                .GroupBy(e => e.ExpenseCategoryId)
                .Select(g => new ExpenseAggregateRow(
                    g.Key,
                    g.Where(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted).Sum(e => e.Amount),
                    g.Where(e => e.Status == ExpenseStatus.PendingApproval).Sum(e => e.Amount),
                    g.Count(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted),
                    g.Where(e => e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted).Max(e => (DateTime?)e.ExpenseDate)
                ))
                .FirstOrDefaultAsync(ct);
        }

        private static OutstandingPayableItemResponse BuildItemResponse(
            ExpenseHeader header,
            OutstandingPayableProfile? profile,
            ExpenseAggregateRow? agg,
            DateTime bahrainToday)
        {
            var totalDue = profile?.TotalDueAmount ?? 0m;
            var openingPaid = profile?.OpeningPaidAmount ?? 0m;
            var paidViaTreasury = agg?.PaidViaTreasury ?? 0m;
            var totalPaid = Math.Round(openingPaid + paidViaTreasury, 3, MidpointRounding.AwayFromZero);
            var pendingAmount = Math.Round(agg?.PendingAmount ?? 0m, 3, MidpointRounding.AwayFromZero);
            var balanceLeft = Math.Round(totalDue - totalPaid, 3, MidpointRounding.AwayFromZero);
            var hasSchedule = profile != null && (totalDue > 0m || openingPaid > 0m || profile.InstallmentAmount.HasValue || profile.NextDueDate.HasValue);

            string computedStatus;
            if (profile?.IsPaused == true)
            {
                computedStatus = "Paused";
            }
            else if (totalDue <= 0m && totalPaid <= 0m && pendingAmount <= 0m)
            {
                computedStatus = "Due Not Set";
            }
            else if (totalDue > 0m && balanceLeft <= 0m)
            {
                computedStatus = "Settled";
            }
            else if (balanceLeft > 0m && profile?.NextDueDate != null && profile.NextDueDate.Value.Date < bahrainToday)
            {
                computedStatus = "Overdue";
            }
            else if (balanceLeft > 0m && totalPaid > 0m)
            {
                computedStatus = "Partially Paid";
            }
            else
            {
                computedStatus = "Active";
            }

            return new OutstandingPayableItemResponse(
                ExpenseHeaderId: header.Id,
                PartyName: header.Name,
                Category: header.Category ?? "Liability",
                HeaderDescription: header.Description,
                PayableType: profile?.PayableType ?? "Other",
                HasScheduleConfigured: hasSchedule,
                TotalDueAmount: totalDue,
                OpeningPaidAmount: openingPaid,
                PaidViaTreasury: paidViaTreasury,
                TotalPaidAmount: totalPaid,
                PendingAmount: pendingAmount,
                BalanceLeft: balanceLeft,
                InstallmentAmount: profile?.InstallmentAmount,
                NextDueDate: profile?.NextDueDate,
                Frequency: profile?.Frequency ?? "OneTime",
                IsPaused: profile?.IsPaused ?? false,
                Status: computedStatus,
                Notes: profile?.Notes,
                PaymentsCount: agg?.PaymentsCount ?? 0,
                LastPaymentDate: agg?.LastPaymentDate,
                UpdatedAt: profile?.UpdatedAt ?? header.UpdatedAt
            );
        }

        private sealed record ExpenseAggregateRow(
            long ExpenseCategoryId,
            decimal PaidViaTreasury,
            decimal PendingAmount,
            int PaymentsCount,
            DateTime? LastPaymentDate);
    }
}
