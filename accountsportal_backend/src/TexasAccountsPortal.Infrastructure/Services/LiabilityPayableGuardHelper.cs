using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Infrastructure.Services
{
    /// <summary>
    /// Shared helper to keep Liability Payable schedule validation & creation DRY across ExpenseService,
    /// ExpenseApprovalService, PendingApprovalsController, and OutstandingPayablesService.
    /// </summary>
    public static class LiabilityPayableGuardHelper
    {
        public static void AttachInitialSchedule(
            IAccountsDbContext db,
            long expenseHeaderId,
            TexasAccountsPortal.Contracts.Expenses.OutstandingPayableSetupDto setup,
            long actorUserId,
            string contextReason)
        {
            var cleanDue = Math.Round(Math.Max(0m, setup.TotalDueAmount), 3, MidpointRounding.AwayFromZero);
            var cleanOpeningPaid = Math.Round(Math.Max(0m, setup.OpeningPaidAmount), 3, MidpointRounding.AwayFromZero);
            var cleanInstallment = setup.InstallmentAmount.HasValue
                ? Math.Round(Math.Max(0m, setup.InstallmentAmount.Value), 3, MidpointRounding.AwayFromZero)
                : (decimal?)null;
            var now = DateTime.UtcNow;

            db.Add(new OutstandingPayableProfile
            {
                ExpenseHeaderId = expenseHeaderId,
                PayableType = NormalizePayableType(setup.PayableType),
                TotalDueAmount = cleanDue,
                OpeningPaidAmount = cleanOpeningPaid,
                InstallmentAmount = cleanInstallment,
                NextDueDate = setup.NextDueDate?.Date,
                Frequency = NormalizeFrequency(setup.Frequency),
                Notes = setup.Notes?.Trim(),
                CreatedBy = actorUserId,
                CreatedAt = now,
                UpdatedAt = now
            });

            if (cleanDue > 0m || cleanOpeningPaid > 0m)
            {
                db.Add(new OutstandingPayableAdjustment
                {
                    ExpenseHeaderId = expenseHeaderId,
                    AdjustmentType = "InitialDue",
                    PreviousDueAmount = 0m,
                    NewDueAmount = cleanDue,
                    DeltaAmount = cleanDue,
                    Reason = cleanOpeningPaid > 0m
                        ? $"{contextReason} (opening paid: {cleanOpeningPaid:N3} BHD)"
                        : contextReason,
                    CreatedBy = actorUserId,
                    CreatedAt = now
                });
            }
        }
        public static async Task ValidatePaymentWithinRemainingDueAsync(
            IAccountsDbContext db,
            ExpenseHeader? header,
            decimal paymentAmount,
            CancellationToken ct)
        {
            if (header == null || !string.Equals(header.Category, "Liability", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var profile = await db.OutstandingPayableProfiles
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.ExpenseHeaderId == header.Id, ct);

            if (profile == null || profile.TotalDueAmount <= 0m)
            {
                return;
            }

            var paidViaTreasury = await db.Expenses
                .AsNoTracking()
                .Where(e => e.ExpenseCategoryId == header.Id &&
                            (e.Status == ExpenseStatus.Approved || e.Status == ExpenseStatus.Posted))
                .SumAsync(e => e.Amount, ct);

            var balanceLeft = Math.Round(profile.TotalDueAmount - (profile.OpeningPaidAmount + paidViaTreasury), 3, MidpointRounding.AwayFromZero);

            if (balanceLeft <= 0m || paymentAmount > balanceLeft + 0.0005m)
            {
                var remainingDisplay = Math.Max(0m, balanceLeft);
                throw new InvalidOperationException(
                    $"Payment amount ({paymentAmount:N3} BHD) exceeds remaining balance left to pay ({remainingDisplay:N3} BHD) for '{header.Name}'. Please increase the Due Amount first.");
            }
        }

        public static string NormalizePayableType(string? rawType)
        {
            if (string.IsNullOrWhiteSpace(rawType)) return "Other";
            var clean = rawType.Trim();
            return clean.ToLowerInvariant() switch
            {
                "tamkeen" or "thamkeen" => "Tamkeen",
                "emi" => "EMI",
                "loan" => "Loan",
                "credit" or "credit_facility" or "credit facility" => "Credit Facility",
                "other" => "Other",
                _ => clean
            };
        }

        public static string NormalizeFrequency(string? rawFreq)
        {
            if (string.IsNullOrWhiteSpace(rawFreq)) return "OneTime";
            var clean = rawFreq.Trim();
            return clean.ToLowerInvariant() switch
            {
                "one_time" or "onetime" or "one-time" => "OneTime",
                "monthly" => "Monthly",
                "quarterly" => "Quarterly",
                "custom" => "Custom",
                _ => clean
            };
        }
    }
}
