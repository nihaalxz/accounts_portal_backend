using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Payroll;
using TexasAccountsPortal.Domain.Entities;

namespace TexasAccountsPortal.Infrastructure.Services;

internal static class StaffSalaryWalletHelper
{
    public static string GetWalletStatus(decimal wallet)
        => wallet < 0m ? "Owed" : wallet > 0m ? "Advance" : "Settled";

    public static StaffWalletTransaction ApplySignedWalletEntry(
        IAccountsDbContext db,
        StaffSalaryProfile profile,
        string transactionType,
        decimal signedAmount,
        string description,
        long actorUserId,
        int? payrollMonth = null,
        int? payrollYear = null,
        long? salaryPaymentId = null,
        long? financialTransactionId = null,
        string? remarks = null,
        DateTime? transactionDate = null)
    {
        var balanceBefore = profile.Wallet;
        profile.AdjustWallet(signedAmount);
        var balanceAfter = profile.Wallet;

        var txn = new StaffWalletTransaction
        {
            SalaryProfileId = profile.Id,
            TransactionType = transactionType,
            Amount = signedAmount,
            BalanceBefore = balanceBefore,
            BalanceAfter = balanceAfter,
            PayrollMonth = payrollMonth,
            PayrollYear = payrollYear,
            SalaryPaymentId = salaryPaymentId,
            FinancialTransactionId = financialTransactionId,
            Description = description,
            Remarks = remarks,
            CreatedBy = actorUserId > 0 ? actorUserId : 1L,
            CreatedAt = transactionDate ?? DateTime.UtcNow
        };

        db.Add(txn);
        return txn;
    }

    public static async Task ApplyPaidSalaryPaymentToWalletAsync(
        IAccountsDbContext db,
        SalaryPayment payment,
        long? financialTransactionId,
        long actorUserId,
        CancellationToken ct)
    {
        if (payment.NetSalary <= 0m)
        {
            return;
        }

        if (payment.Id > 0 && await db.StaffWalletTransactions.AnyAsync(t => t.SalaryPaymentId == payment.Id, ct))
        {
            return;
        }

        var profile = payment.SalaryProfile
            ?? await db.StaffSalaryProfiles.FirstOrDefaultAsync(p => p.Id == payment.SalaryProfileId, ct);
        if (profile == null)
        {
            return;
        }

        var periodLabel = $"{payment.PayrollMonth:D2}/{payment.PayrollYear}";
        var payoutType = (payment.PayoutType ?? "SalaryPayout").Trim();

        if (string.Equals(payoutType, "ExtraIncentive", StringComparison.OrdinalIgnoreCase))
        {
            ApplySignedWalletEntry(
                db,
                profile,
                StaffWalletTransactionTypes.ExtraIncentiveAccrual,
                -payment.NetSalary,
                $"Extra incentive earned ({periodLabel})",
                actorUserId,
                payrollMonth: payment.PayrollMonth,
                payrollYear: payment.PayrollYear,
                salaryPaymentId: payment.Id,
                financialTransactionId: financialTransactionId,
                remarks: payment.Remarks);

            ApplySignedWalletEntry(
                db,
                profile,
                StaffWalletTransactionTypes.ExtraIncentivePayout,
                payment.NetSalary,
                $"Extra incentive paid ({periodLabel})",
                actorUserId,
                payrollMonth: payment.PayrollMonth,
                payrollYear: payment.PayrollYear,
                salaryPaymentId: payment.Id,
                financialTransactionId: financialTransactionId,
                remarks: payment.Remarks);
            return;
        }

        var txType = string.Equals(payoutType, "Advance", StringComparison.OrdinalIgnoreCase)
            ? StaffWalletTransactionTypes.Advance
            : StaffWalletTransactionTypes.SalaryPayout;

        var descPrefix = txType == StaffWalletTransactionTypes.Advance ? "Salary advance paid" : "Salary payout";
        ApplySignedWalletEntry(
            db,
            profile,
            txType,
            payment.NetSalary,
            $"{descPrefix} ({periodLabel})",
            actorUserId,
            payrollMonth: payment.PayrollMonth,
            payrollYear: payment.PayrollYear,
            salaryPaymentId: payment.Id,
            financialTransactionId: financialTransactionId,
            remarks: payment.Remarks);
    }

    public static StaffWalletTransactionResponse MapTransaction(StaffWalletTransaction t)
        => new(
            t.Id,
            t.SalaryProfileId,
            t.TransactionType,
            t.Amount,
            t.BalanceBefore,
            t.BalanceAfter,
            t.PayrollMonth,
            t.PayrollYear,
            t.SalaryPaymentId,
            t.FinancialTransactionId,
            t.Description,
            t.Remarks,
            t.CreatedBy,
            t.CreatedAt);
}
