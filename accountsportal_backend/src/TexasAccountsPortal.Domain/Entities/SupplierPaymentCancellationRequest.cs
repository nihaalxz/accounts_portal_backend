using System;

namespace TexasAccountsPortal.Domain.Entities
{
    public class SupplierPaymentCancellationRequest
    {
        public long Id { get; set; }
        public string DocumentNumber { get; set; } = "SPC-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        public long SupplierPaymentId { get; set; }
        public string? SupplierPaymentDocumentNumber { get; set; }
        public long SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public string ServiceType { get; set; } = string.Empty;
        public string ExternalReference { get; set; } = string.Empty;
        public string? BookingDocumentNumber { get; set; }
        public decimal Amount { get; set; }
        public string PaymentMethod { get; set; } = string.Empty;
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
