using System;

namespace TexasAccountsPortal.Domain.Entities
{
    /// <summary>
    /// 1-to-1 schedule & obligation profile attached to an ExpenseHeader (payment_categories) under the Liability bucket.
    /// Paid and pending amounts are aggregated live from the payments (Expenses) table so /payments and /outstanding-payables stay synchronized.
    /// </summary>
    public class OutstandingPayableProfile
    {
        public long Id { get; set; }
        public long ExpenseHeaderId { get; set; }
        public string PayableType { get; set; } = "Other";
        public decimal TotalDueAmount { get; set; }
        public decimal OpeningPaidAmount { get; set; }
        public decimal? InstallmentAmount { get; set; }
        public DateTime? NextDueDate { get; set; }
        public string Frequency { get; set; } = "OneTime";
        public bool IsPaused { get; set; }
        public string? Notes { get; set; }
        public long CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        public ExpenseHeader ExpenseHeader { get; set; } = null!;
    }
}
