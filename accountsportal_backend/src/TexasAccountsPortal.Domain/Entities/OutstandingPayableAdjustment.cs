using System;

namespace TexasAccountsPortal.Domain.Entities
{
    /// <summary>
    /// Immutable audit entry recording initial due configuration and subsequent due/balance adjustments for a Liability header.
    /// </summary>
    public class OutstandingPayableAdjustment
    {
        public long Id { get; set; }
        public long ExpenseHeaderId { get; set; }
        public string AdjustmentType { get; set; } = "InitialDue";
        public decimal PreviousDueAmount { get; set; }
        public decimal NewDueAmount { get; set; }
        public decimal DeltaAmount { get; set; }
        public string Reason { get; set; } = string.Empty;
        public long CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ExpenseHeader ExpenseHeader { get; set; } = null!;
    }
}
