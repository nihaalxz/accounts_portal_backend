using System;
using System.Collections.Generic;

namespace TexasAccountsPortal.Contracts.DealCancellations
{
    public record CreateDealCancellationRequest(
        string ServiceType,
        long EntityId,
        string? Reason = null,
        decimal AdditionalDeduction = 0m,
        bool DirectApprove = false
    );

    public record ReviewDealCancellationRequest(
        string? ReviewNote = null,
        decimal AdditionalDeduction = 0m
    );

    public record DealCancellationResponse(
        long Id,
        string ServiceType,
        long EntityId,
        string? DocumentNumber,
        string ClientType,
        long? HeadId,
        long? AgentId,
        string RecipientName,
        string? SalesmanName,
        decimal PayableAmount,
        decimal ApprovedSupplierCost,
        decimal AdditionalDeduction,
        decimal RecreditAmount,
        string? Reason,
        string Status,
        long RequestedByUserId,
        string RequestedByName,
        DateTime RequestedAt,
        long? ReviewedByUserId,
        string? ReviewedByName,
        DateTime? ReviewedAt,
        string? ReviewNote,
        bool IsReadOnly = false,
        string? SourcePortal = null
    );

    public record DealCancellationSummaryCounts(
        int PendingCount,
        decimal PendingTotalAmount,
        int ApprovedCount,
        int RejectedCount
    );

    public record DealCancellationListResponse(
        List<DealCancellationResponse> Items,
        int TotalCount,
        int Page,
        int PageSize,
        DealCancellationSummaryCounts Summary
    );

    public record DealCancelExecutionResult(
        bool Success,
        int StatusCode,
        string ServiceType,
        long EntityId,
        string? DocumentNumber,
        string ProcessingStatus,
        bool OperationClosed,
        decimal RecreditedAmount,
        string? RecipientType,
        long? RecipientId,
        decimal ApprovedSupplierCost = 0m,
        decimal AdditionalDeduction = 0m,
        string? Message = null
    );
}
