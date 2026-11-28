using System;

namespace TexasAccountsPortal.Domain.Entities
{
    public class StaffSalaryProfile
    {
        public long Id { get; set; }
        public string PortalType { get; set; } = "Account"; // "Account", "Sales", "Operational", "Other"
        public long PortalUserId { get; set; }
        public string EmployeeName { get; set; } = string.Empty;
        public string EmployeeEmail { get; set; } = string.Empty;
        public string EmployeeCode { get; set; } = string.Empty;
        public string? Designation { get; set; }
        public decimal BasicSalary { get; set; }
        public decimal DefaultMonthlyIncentive { get; set; }
        public string Currency { get; set; } = "BHD";

        /// <summary>
        /// Signed running salary wallet balance:
        /// &gt; 0: Salary paid ahead / advance held by staff
        /// &lt; 0: Salary owed to staff by the company
        /// = 0: Settled
        /// </summary>
        public decimal Wallet { get; private set; }

        public DateTime EffectiveFrom { get; set; } = DateTime.UtcNow;
        public DateTime? EffectiveTo { get; set; }
        public string Status { get; set; } = "Active"; // "Active", "Inactive"
        public string? Remarks { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; } = DateTime.UtcNow;
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Credits the salary wallet (payout, advance, or non-cash deduction): moves balance toward positive.
        /// </summary>
        public void CreditWallet(decimal amount)
        {
            if (amount <= 0)
                throw new ArgumentException("Credit amount must be positive.", nameof(amount));

            Wallet += amount;
            UpdatedAt = DateTime.UtcNow;
        }

        /// <summary>
        /// Debits the salary wallet (month-end accrual or extra incentive earned): moves balance toward negative (owed).
        /// </summary>
        public void DebitWallet(decimal amount)
        {
            if (amount <= 0)
                throw new ArgumentException("Debit amount must be positive.", nameof(amount));

            Wallet -= amount;
            UpdatedAt = DateTime.UtcNow;
        }

        /// <summary>
        /// Applies a signed adjustment (positive or negative) to the wallet.
        /// </summary>
        public void AdjustWallet(decimal signedAmount)
        {
            Wallet += signedAmount;
            UpdatedAt = DateTime.UtcNow;
        }

        /// <summary>
        /// Sets the initial/opening wallet balance (positive = advance, negative = owed).
        /// </summary>
        public void SetOpeningWallet(decimal amount)
        {
            Wallet = amount;
            UpdatedAt = DateTime.UtcNow;
        }
    }
}
