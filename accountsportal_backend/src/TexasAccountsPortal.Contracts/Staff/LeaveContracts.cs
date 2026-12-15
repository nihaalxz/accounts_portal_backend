using System;
using System.Collections.Generic;

namespace TexasAccountsPortal.Contracts.Staff
{
    public record LeaveProofDto(
        long Id,
        long LeaveRequestId,
        string FileName,
        string ContentType,
        long SizeBytes,
        DateTime UploadedAt
    );

    public record StaffLeaveRequestResponse(
        long Id,
        string PortalType,
        long PortalUserId,
        long? SalaryProfileId,
        string StaffName,
        string StaffEmail,
        string EmployeeCode,
        string LeaveType,
        string DurationType,
        string? HalfDaySession,
        DateTime StartDate,
        DateTime EndDate,
        decimal TotalDays,
        string Description,
        string Status,
        bool DeductFromWallet,
        string? WalletAdjustmentType,
        decimal WalletImpactAmount,
        long? WalletTransactionId,
        DateTime? WalletPostedAt,
        long? ReviewedByUserId,
        string? ReviewedByName,
        string? ReviewRemarks,
        DateTime? ReviewedAt,
        long CreatedByUserId,
        string CreatedByName,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        List<LeaveProofDto> Proofs
    );
}
