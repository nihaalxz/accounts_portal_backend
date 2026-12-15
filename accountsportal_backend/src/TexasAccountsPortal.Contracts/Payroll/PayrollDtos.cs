using System;
using System.Collections.Generic;

namespace TexasAccountsPortal.Contracts.Payroll
{
    public record CreateSalaryProfileRequest(
        string PortalType, // "Account" | "Sales" | "Operational" | "Other"
        long PortalUserId,
        string? EmployeeCode = null,
        decimal BasicSalary = 0m,
        decimal DefaultMonthlyIncentive = 0m,
        string? Currency = "BHD",
        DateTime EffectiveFrom = default,
        string? Remarks = null,
        decimal? OpeningBalance = null,
        string? EmployeeName = null,
        string? EmployeeEmail = null,
        string? Designation = null
    );

    public record UpdateSalaryProfileRequest(
        decimal NewBasicSalary,
        decimal NewMonthlyIncentive,
        string Reason,
        DateTime EffectiveDate,
        string? Remarks
    );

    public record UpdateSalaryProfileStatusRequest(
        string Status, // "Active" | "Inactive"
        string? Remarks = null
    );

    public record SalaryProfileResponse(
        long Id,
        string PortalType,
        long PortalUserId,
        string EmployeeName,
        string EmployeeEmail,
        string EmployeeCode,
        decimal BasicSalary,
        decimal DefaultMonthlyIncentive,
        string Currency,
        DateTime EffectiveFrom,
        DateTime? EffectiveTo,
        string Status,
        string? Remarks,
        DateTime CreatedAt,
        DateTime? UpdatedAt,
        decimal Wallet = 0m,
        string? Designation = null
    );

    public record SalaryRevisionResponse(
        long Id,
        long SalaryProfileId,
        decimal OldBasicSalary,
        decimal NewBasicSalary,
        decimal OldMonthlyIncentive,
        decimal NewMonthlyIncentive,
        string Reason,
        DateTime EffectiveDate,
        long ChangedBy,
        DateTime CreatedAt
    );

    public record CreateSalaryPaymentRequest(
        long SalaryProfileId,
        int PayrollMonth,
        int PayrollYear,
        decimal BasicSalary,
        decimal Incentive,
        decimal Bonus,
        decimal Allowance,
        decimal Deduction,
        string? PaymentMethod, // "Unassigned" | "Cash Account" | "Bank Account"
        long? CashAccountId,
        long? BankAccountId,
        string? TransactionReference,
        DateTime PaymentDate,
        string? Status, // "PendingAccount" | "Pending" | "Paid"
        string? Remarks,
        string? PayoutType = null // "SalaryPayout" | "Advance" | "ExtraIncentive"
    );

    public record AssignSalaryPaymentAccountRequest(
        string PaymentMethod, // "Cash Account" | "Bank Account"
        long? CashAccountId,
        long? BankAccountId,
        string? TransactionReference = null,
        string? Remarks = null
    );

    public record UpdateSalaryPaymentStatusRequest(
        string Status, // "Paid" | "Cancelled"
        string? Remarks
    );

    public record SalaryPaymentResponse(
        long Id,
        long SalaryProfileId,
        string PortalType,
        long PortalUserId,
        string EmployeeName,
        string EmployeeCode,
        int PayrollMonth,
        int PayrollYear,
        decimal BasicSalary,
        decimal Incentive,
        decimal Bonus,
        decimal Allowance,
        decimal Deduction,
        decimal NetSalary,
        string PaymentMethod,
        long? CashAccountId,
        string? CashAccountName,
        long? BankAccountId,
        string? BankAccountName,
        string TransactionReference,
        DateTime PaymentDate,
        long PaidByUserId,
        string Status,
        string? Remarks,
        DateTime CreatedAt,
        DateTime? UpdatedAt,
        string PayoutType = "SalaryPayout"
    );
    public record StaffUserLookupResponse(
        string PortalType,
        long PortalUserId,
        string Name,
        string Email,
        string? Role
    );

    public record StaffWalletSummaryResponse(
        long SalaryProfileId,
        string PortalType,
        long PortalUserId,
        string EmployeeName,
        string EmployeeEmail,
        string EmployeeCode,
        decimal BasicSalary,
        decimal DefaultMonthlyIncentive,
        string Currency,
        decimal Wallet,
        string WalletStatus, // "Owed" | "Advance" | "Settled"
        DateTime EffectiveFrom,
        string Status,
        int? LastAccruedMonth,
        int? LastAccruedYear,
        DateTime? LastTransactionAt,
        string? Designation = null,
        decimal PeriodAdvances = 0m,
        decimal PeriodPaidAmount = 0m
    );

    public record StaffWalletsDashboardResponse(
        decimal TotalOwedToStaff,
        decimal TotalAdvancesPaid,
        decimal NetWalletBalance,
        int OwedStaffCount,
        int AdvanceStaffCount,
        int SettledStaffCount,
        List<StaffWalletSummaryResponse> Wallets,
        decimal TotalPeriodAdvances = 0m,
        int PeriodAdvanceStaffCount = 0,
        decimal TotalPeriodPaidAmount = 0m,
        int PeriodPaidStaffCount = 0
    );

    public record StaffWalletTransactionResponse(
        long Id,
        long SalaryProfileId,
        string TransactionType,
        decimal Amount,
        decimal BalanceBefore,
        decimal BalanceAfter,
        int? PayrollMonth,
        int? PayrollYear,
        long? SalaryPaymentId,
        long? FinancialTransactionId,
        string Description,
        string? Remarks,
        long CreatedBy,
        DateTime CreatedAt
    );

    public record StaffWalletStatementResponse(
        StaffWalletSummaryResponse Profile,
        List<StaffWalletTransactionResponse> Transactions
    );

    public record SelfSalaryWalletResponse(
        bool HasProfile,
        StaffWalletSummaryResponse? Profile,
        List<StaffWalletTransactionResponse> Transactions
    );

    public record MonthlyAccrualPreviewItemResponse(
        long SalaryProfileId,
        string EmployeeName,
        string EmployeeCode,
        string PortalType,
        decimal BasicSalary,
        decimal DefaultMonthlyIncentive,
        decimal CurrentWallet,
        bool AlreadyAccrued,
        DateTime EffectiveFrom
    );

    public record MonthlyAccrualItemRequest(
        long SalaryProfileId,
        decimal ExtraIncentive = 0m,
        decimal Deduction = 0m,
        string? Remarks = null
    );

    public record RunMonthlyAccrualRequest(
        int PayrollMonth,
        int PayrollYear,
        List<MonthlyAccrualItemRequest>? Items = null,
        DateTime? TransactionDate = null
    );

    public record RunMonthlyAccrualResponse(
        int PayrollMonth,
        int PayrollYear,
        int AccruedCount,
        int SkippedCount,
        decimal TotalAccruedAmount,
        List<StaffWalletTransactionResponse> CreatedTransactions
    );

    public record WalletAdjustmentRequest(
        string AdjustmentType, // "OpeningBalance" | "ExtraIncentive" | "Deduction" | "Adjustment"
        decimal Amount,
        string Description,
        int? PayrollMonth = null,
        int? PayrollYear = null,
        string? Remarks = null,
        DateTime? TransactionDate = null
    );

    public record PayrollScheduleResponse(
        bool AutoAccrualEnabled,
        bool UseLastDayOfMonth,
        int AccrualDayOfMonth,
        int AccrualHourAst,
        DateTimeOffset NextScheduledRunAst,
        DateTime UpdatedAt
    );

    public record UpdatePayrollScheduleRequest(
        bool AutoAccrualEnabled,
        bool UseLastDayOfMonth,
        int AccrualDayOfMonth,
        int AccrualHourAst
    );
}