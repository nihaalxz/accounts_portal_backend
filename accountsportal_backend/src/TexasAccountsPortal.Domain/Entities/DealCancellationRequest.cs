using System;

namespace TexasAccountsPortal.Domain.Entities
{
    public class DealCancellationRequest
    {
        public long Id { get; set; }
        public string ServiceType { get; set; } = string.Empty; // Flight | Hotel | Holiday | VFS | Transport | Other
        public long EntityId { get; set; }
        public string? DocumentNumber { get; set; }
        public string ClientType { get; set; } = "customer"; // customer | agent
        public long? HeadId { get; set; }
        public long? AgentId { get; set; }
        public string RecipientName { get; set; } = string.Empty;
        public string? SalesmanName { get; set; }
        public decimal PayableAmount { get; set; }
        public decimal ApprovedSupplierCost { get; set; }
        public decimal AdditionalDeduction { get; set; }
        public decimal RecreditAmount { get; set; }
        public string? Reason { get; set; }
        public string Status { get; set; } = "Pending"; // Pending | Approved | Rejected
        public long RequestedByUserId { get; set; }
        public string RequestedByName { get; set; } = string.Empty;
        public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
        public long? ReviewedByUserId { get; set; }
        public string? ReviewedByName { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? ReviewNote { get; set; }
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();
    }
}
