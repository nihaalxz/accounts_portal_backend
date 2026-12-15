using System;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Domain.Entities
{
    public class Journal
    {
        public const string EntryModeTransfer = "transfer";
        public const string EntryModeDirectSettlement = "direct_settlement";
        public const string EntryModeDirectReversal = "direct_reversal";
        private const string ModeMarker = "MODE:";

        public long Id { get; set; }
        public string JournalNumber { get; set; } = string.Empty;
        public string? TransferReference { get; set; }
        public string DebitPartyType { get; set; } = string.Empty; // "agent", "supplier", "head", "bank", "cash"
        public long DebitPartyId { get; set; }
        public string CreditPartyType { get; set; } = string.Empty; // "agent", "supplier", "head", "bank", "cash"
        public long CreditPartyId { get; set; }
        public decimal Amount { get; set; }
        public FinancialTransactionStatus Status { get; set; } = FinancialTransactionStatus.Pending;
        public string? Note { get; set; }
        public long? CreatedBy { get; set; }
        public long? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        public static string NormalizeEntryMode(string? mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
                return EntryModeTransfer;

            var normalized = mode.Trim().ToLowerInvariant();
            return normalized switch
            {
                EntryModeTransfer => EntryModeTransfer,
                EntryModeDirectSettlement => EntryModeDirectSettlement,
                EntryModeDirectReversal => EntryModeDirectReversal,
                _ => throw new ArgumentException($"Unsupported journal entry mode '{mode}'.")
            };
        }

        public static string? BuildTransferReference(string? journalNumber, string entryMode)
        {
            var normalized = NormalizeEntryMode(entryMode);
            if (normalized == EntryModeTransfer)
                return journalNumber;

            return string.IsNullOrWhiteSpace(journalNumber)
                ? $"{ModeMarker}{normalized}"
                : $"{journalNumber}|{ModeMarker}{normalized}";
        }

        public string GetEntryMode()
        {
            if (string.IsNullOrWhiteSpace(TransferReference))
                return EntryModeTransfer;

            var idx = TransferReference.IndexOf(ModeMarker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return EntryModeTransfer;

            var modePart = TransferReference[(idx + ModeMarker.Length)..].Trim().ToLowerInvariant();
            return modePart switch
            {
                EntryModeDirectSettlement => EntryModeDirectSettlement,
                EntryModeDirectReversal => EntryModeDirectReversal,
                _ => EntryModeTransfer
            };
        }

        public string? GetCleanTransferReference()
        {
            if (string.IsNullOrWhiteSpace(TransferReference))
                return null;

            if (TransferReference.StartsWith(ModeMarker, StringComparison.OrdinalIgnoreCase))
                return null;

            var pipeIdx = TransferReference.IndexOf($"|{ModeMarker}", StringComparison.OrdinalIgnoreCase);
            return pipeIdx >= 0 ? TransferReference[..pipeIdx] : TransferReference;
        }
    }
}
