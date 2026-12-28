using System;

namespace TexasAccountsPortal.Contracts.SupplierPayments
{
    public record CreateSupplierPaymentRequest(
        long? SupplierId,
        decimal Amount,
        string PaymentMethod, // "bank_transfer", "cash", "credit", "supplier_wallet"
        string? SourceAccountId, // e.g. "bank_1" or "account_2" to map legacy format
        string? ReferenceNumber,
        string? ExternalReference, // service_id
        string? ServiceType, // service_type
        string? Description,
        string? SupplierName = null,
        bool IsWalkIn = false
    );

    public record ApproveSupplierPaymentRequest(long ApprovedBy);

    public record UpdateSupplierPaymentRequest(
        decimal Amount,
        string? ReferenceNumber,
        string? Description,
        long? SupplierId,
        string? PaymentMethod = null,
        string? SourceAccountId = null
    );

    public record RejectSupplierPaymentRequest(string? Reason);

    public record SupplierPaymentResponse(
        long Id,
        long? SupplierId,
        decimal Amount,
        string Currency,
        string PaymentMethod,
        string? SourceType,
        long? SourceBankId,
        long? SourceAccountId,
        string? ReferenceNumber,
        string? ExternalReference,
        string? Description,
        string Status,
        long RequestedByUserId,
        DateTime RequestedAt,
        long? ApprovedByUserId,
        DateTime? ApprovedAt,
        long? RejectedByUserId,
        DateTime? RejectedAt,
        string? RejectionReason,
        string? CorrelationId,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        string? RowVersion,
        string? RequestedByName = null,
        string? SourceBankName = null,
        string? SourceAccountName = null,
        string? ServiceType = null,
        string? DocumentNumber = null,
        bool IsWalkIn = false,
        string? SupplierName = null,
        long? CancelledByUserId = null,
        DateTime? CancelledAt = null,
        string? CancellationReason = null
    );

    public record CreateSupplierPaymentCancellationRequest(
        long SupplierPaymentId,
        string? Reason = null,
        bool DirectApprove = false
    );

    public record ReviewSupplierPaymentCancellationRequest(
        string? ReviewNote = null
    );

    public record SupplierPaymentCancellationResponse(
        long Id,
        string DocumentNumber,
        long SupplierPaymentId,
        string? SupplierPaymentDocumentNumber,
        long SupplierId,
        string SupplierName,
        string ServiceType,
        string ExternalReference,
        string? BookingDocumentNumber,
        decimal Amount,
        string PaymentMethod,
        string? Reason,
        string Status,
        long RequestedByUserId,
        string RequestedByName,
        DateTime RequestedAt,
        long? ReviewedByUserId,
        string? ReviewedByName,
        DateTime? ReviewedAt,
        string? ReviewNote
    );

    public record SupplierPaymentCancellationSummaryCounts(
        int PendingCount,
        decimal PendingTotalAmount,
        int ApprovedCount,
        int RejectedCount
    );

    public record SupplierPaymentCancellationListResponse(
        System.Collections.Generic.List<SupplierPaymentCancellationResponse> Items,
        int TotalCount,
        int Page,
        int PageSize,
        SupplierPaymentCancellationSummaryCounts Summary
    );
}
