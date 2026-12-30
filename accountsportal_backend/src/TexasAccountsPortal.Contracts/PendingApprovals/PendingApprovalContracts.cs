using System;

namespace TexasAccountsPortal.Contracts.PendingApprovals
{
    public record SubmitPendingApprovalRequest(
        string EntityType,
        string PayloadJson,
        string SubmittedByName
    );

    public record PendingApprovalResponse(
        long Id,
        string EntityType,
        string PayloadJson,
        string SubmittedByName,
        long SubmittedByUserId,
        DateTime SubmittedAt,
        string Status,
        string? ReviewedByName,
        DateTime? ReviewedAt
    );

    public record PendingApprovalsSummaryResponse(
        int Approvals,
        int Expenses,
        int Transactions,
        int Journals,
        int PurchaseReturns,
        int SalesReturns,
        int SupplierSettlements,
        int SalaryPayouts,
        int DealCancellations,
        int Total,
        int SupplierPaymentCancellations = 0,
        int HeadDiscounts = 0
    );
}
