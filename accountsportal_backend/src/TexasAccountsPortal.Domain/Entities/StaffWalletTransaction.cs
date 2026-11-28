using System;

namespace TexasAccountsPortal.Domain.Entities
{
    public static class StaffWalletTransactionTypes
    {
        public const string OpeningBalance = "OpeningBalance";
        public const string MonthlyAccrual = "MonthlyAccrual";
        public const string SalaryPayout = "SalaryPayout";
        public const string Advance = "Advance";
        public const string ExtraIncentiveAccrual = "ExtraIncentiveAccrual";
        public const string ExtraIncentivePayout = "ExtraIncentivePayout";
        public const string Deduction = "Deduction";
        public const string Adjustment = "Adjustment";
        public const string Reversal = "Reversal";
    }

    public class StaffWalletTransaction
    {
        public long Id { get; set; }
        public long SalaryProfileId { get; set; }
        public string TransactionType { get; set; } = StaffWalletTransactionTypes.Adjustment;

        /// <summary>
        /// Signed change applied to Wallet: negative moves toward owed, positive moves toward paid/settled.
        /// </summary>
        public decimal Amount { get; set; }
        public decimal BalanceBefore { get; set; }
        public decimal BalanceAfter { get; set; }

        public int? PayrollMonth { get; set; }
        public int? PayrollYear { get; set; }
        public long? SalaryPaymentId { get; set; }
        public long? FinancialTransactionId { get; set; }

        public string Description { get; set; } = string.Empty;
        public string? Remarks { get; set; }
        public long CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public StaffSalaryProfile? SalaryProfile { get; set; }
    }
}
