using System;

namespace TexasAccountsPortal.Contracts.HeadDiscounts
{
    public record CreateHeadDiscountRequest(
        string RecipientType,
        long RecipientId,
        decimal Amount,
        string Description,
        string? Reference = null,
        string? Notes = null
    );

    public record RejectHeadDiscountRequest(
        string? Reason = null
    );

    public record HeadDiscountResponse(
        long Id,
        string DocumentNumber,
        string RecipientType,
        long RecipientId,
        string RecipientName,
        decimal Amount,
        string Description,
        string? Reference,
        string? Notes,
        string Status,
        long RequestedByUserId,
        string? RequestedByName,
        DateTime RequestedAt,
        long? ApprovedByUserId,
        string? ApprovedByName,
        DateTime? ApprovedAt,
        long? RejectedByUserId,
        string? RejectedByName,
        DateTime? RejectedAt,
        string? RejectionReason,
        string CorrelationId,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        string? RowVersion
    );
}
