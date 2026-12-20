using System;
using System.Collections.Generic;

namespace TexasAccountsPortal.Contracts.OutstandingPayables
{
    public record OutstandingPayableItemResponse(
        long ExpenseHeaderId,
        string PartyName,
        string Category,
        string? HeaderDescription,
        string PayableType,
        bool HasScheduleConfigured,
        decimal TotalDueAmount,
        decimal OpeningPaidAmount,
        decimal PaidViaTreasury,
        decimal TotalPaidAmount,
        decimal PendingAmount,
        decimal BalanceLeft,
        decimal? InstallmentAmount,
        DateTime? NextDueDate,
        string Frequency,
        bool IsPaused,
        string Status,
        string? Notes,
        int PaymentsCount,
        DateTime? LastPaymentDate,
        DateTime? UpdatedAt
    );

    public record OutstandingPayablesSummaryResponse(
        int TotalPartiesCount,
        int ActiveCount,
        int OverdueCount,
        int SettledCount,
        int DueNotSetCount,
        decimal TotalDue,
        decimal TotalPaid,
        decimal TotalPendingApproval,
        decimal TotalBalanceLeft
    );

    public record OutstandingPayablesOverviewResponse(
        OutstandingPayablesSummaryResponse Summary,
        List<OutstandingPayableItemResponse> Items
    );

    public record OutstandingPayableAdjustmentItem(
        long Id,
        string AdjustmentType,
        decimal PreviousDueAmount,
        decimal NewDueAmount,
        decimal DeltaAmount,
        string Reason,
        long CreatedBy,
        string CreatedByName,
        DateTime CreatedAt
    );

    public record OutstandingPayablePaymentItem(
        long ExpenseId,
        string ExpenseNumber,
        decimal Amount,
        string PaymentMethod,
        long? SourceAccountId,
        string? SourceAccountName,
        long? SourceBankId,
        string? SourceBankName,
        DateTime ExpenseDate,
        string Status,
        string Description,
        string? Notes,
        DateTime CreatedAt
    );

    public record OutstandingPayableDetailResponse(
        OutstandingPayableItemResponse Payable,
        List<OutstandingPayableAdjustmentItem> Adjustments,
        List<OutstandingPayablePaymentItem> Payments
    );

    public record UpsertOutstandingPayableRequest(
        string PayableType,
        decimal TotalDueAmount,
        decimal OpeningPaidAmount,
        decimal? InstallmentAmount,
        DateTime? NextDueDate,
        string? Frequency,
        bool IsPaused,
        string? Notes,
        string? Reason
    );

    public record AdjustOutstandingPayableDueRequest(
        string AdjustmentMode, // "increase" | "decrease" | "set_due" | "set_balance_left"
        decimal Amount,
        string Reason
    );

    public record PayOutstandingPayableRequest(
        decimal Amount,
        string? Description,
        string PaymentMethod, // "cash" | "bank_transfer" | "bank"
        long? SourceAccountId,
        long? SourceBankId,
        string? Notes,
        DateTime ExpenseDate
    );
}
