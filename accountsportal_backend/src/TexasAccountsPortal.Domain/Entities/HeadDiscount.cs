using System;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Domain.Entities
{
    /// <summary>
    /// Represents a non-cash discount credited directly to a Customer Head or Agent wallet.
    /// Does not touch Bank or Cash accounts; requires Master Accountant approval when submitted by a normal accountant.
    /// </summary>
    public class HeadDiscount
    {
        public long Id { get; private set; }
        public string DocumentNumber { get; private set; } = string.Empty;
        public RecipientType RecipientType { get; private set; }
        public long RecipientId { get; private set; }
        public string RecipientName { get; private set; } = string.Empty;
        public decimal Amount { get; private set; }
        public string Description { get; private set; } = string.Empty;
        public string? Reference { get; private set; }
        public string? Notes { get; private set; }
        public FinancialTransactionStatus Status { get; private set; } = FinancialTransactionStatus.Pending;

        public long RequestedByUserId { get; private set; }
        public DateTime RequestedAt { get; private set; }
        public long? ApprovedByUserId { get; private set; }
        public DateTime? ApprovedAt { get; private set; }
        public long? RejectedByUserId { get; private set; }
        public DateTime? RejectedAt { get; private set; }
        public string? RejectionReason { get; private set; }

        public string CorrelationId { get; private set; } = string.Empty;
        public DateTime CreatedAt { get; private set; }
        public DateTime UpdatedAt { get; private set; }
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        private HeadDiscount() { }

        public static HeadDiscount Create(
            string documentNumber,
            RecipientType recipientType,
            long recipientId,
            string recipientName,
            decimal amount,
            string description,
            long requestedByUserId,
            string? reference = null,
            string? notes = null,
            string? correlationId = null)
        {
            if (recipientType != RecipientType.Head && recipientType != RecipientType.Agent)
                throw new ArgumentException("RecipientType must be Head (Customer) or Agent.", nameof(recipientType));
            if (recipientId <= 0)
                throw new ArgumentException("RecipientId must be positive.", nameof(recipientId));
            if (amount <= 0)
                throw new ArgumentException("Discount amount must be greater than zero.", nameof(amount));
            if (string.IsNullOrWhiteSpace(description))
                throw new ArgumentException("Discount description is required.", nameof(description));

            var now = DateTime.UtcNow;
            var roundedAmount = Math.Round(amount, 3, MidpointRounding.AwayFromZero);

            return new HeadDiscount
            {
                DocumentNumber = string.IsNullOrWhiteSpace(documentNumber)
                    ? $"TXSDISC-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}"
                    : documentNumber.Trim(),
                RecipientType = recipientType,
                RecipientId = recipientId,
                RecipientName = string.IsNullOrWhiteSpace(recipientName) ? $"{recipientType} #{recipientId}" : recipientName.Trim(),
                Amount = roundedAmount,
                Description = description.Trim(),
                Reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(),
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                Status = FinancialTransactionStatus.Pending,
                RequestedByUserId = requestedByUserId,
                RequestedAt = now,
                CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString() : correlationId,
                CreatedAt = now,
                UpdatedAt = now
            };
        }

        public void Approve(long approvedByUserId)
        {
            if (Status != FinancialTransactionStatus.Pending)
                throw new InvalidOperationException($"Only pending head discounts can be approved. Current status: {Status}.");

            var now = DateTime.UtcNow;
            Status = FinancialTransactionStatus.Approved;
            ApprovedByUserId = approvedByUserId;
            ApprovedAt = now;
            UpdatedAt = now;
        }

        public void Reject(long rejectedByUserId, string? reason)
        {
            if (Status != FinancialTransactionStatus.Pending)
                throw new InvalidOperationException($"Only pending head discounts can be rejected. Current status: {Status}.");

            var now = DateTime.UtcNow;
            Status = FinancialTransactionStatus.Rejected;
            RejectedByUserId = rejectedByUserId;
            RejectedAt = now;
            RejectionReason = string.IsNullOrWhiteSpace(reason) ? "Rejected by Master Accountant" : reason.Trim();
            UpdatedAt = now;
        }
    }
}
