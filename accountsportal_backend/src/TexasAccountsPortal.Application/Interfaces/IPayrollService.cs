using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.Payroll;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface IPayrollService
    {
        Task<IEnumerable<StaffUserLookupResponse>> GetAllStaffUsersAsync(CancellationToken ct = default);
        Task<IEnumerable<SalaryProfileResponse>> GetSalaryProfilesAsync(string? portalType = null, string? status = null, CancellationToken ct = default);
        Task<SalaryProfileResponse?> GetSalaryProfileByIdAsync(long id, CancellationToken ct = default);
        Task<SalaryProfileResponse> CreateSalaryProfileAsync(CreateSalaryProfileRequest request, CancellationToken ct = default);
        Task<SalaryProfileResponse> UpdateSalaryProfileAsync(long id, UpdateSalaryProfileRequest request, long changedByUserId, CancellationToken ct = default);
        Task<SalaryProfileResponse> UpdateSalaryProfileStatusAsync(long id, UpdateSalaryProfileStatusRequest request, long actionUserId, CancellationToken ct = default);
        Task<IEnumerable<SalaryRevisionResponse>> GetSalaryRevisionsAsync(long salaryProfileId, CancellationToken ct = default);

        Task<IEnumerable<SalaryPaymentResponse>> GetSalaryPaymentsAsync(string? status = null, int? month = null, int? year = null, string? portalType = null, CancellationToken ct = default);
        Task<IEnumerable<SalaryPaymentResponse>> GetSalaryPaymentsAsync(string? status, int? month, int? year, string? portalType, System.DateTime? startDate, System.DateTime? endDate, int? page, int? pageSize, CancellationToken ct = default);
        Task<SalaryPaymentResponse?> GetSalaryPaymentByIdAsync(long id, CancellationToken ct = default);
        Task<SalaryPaymentResponse> CreateSalaryPaymentAsync(CreateSalaryPaymentRequest request, long paidByUserId, CancellationToken ct = default);
        Task<SalaryPaymentResponse> AssignSalaryPaymentAccountAsync(long id, AssignSalaryPaymentAccountRequest request, long actionUserId, CancellationToken ct = default);
        Task<SalaryPaymentResponse> UpdateSalaryPaymentStatusAsync(long id, UpdateSalaryPaymentStatusRequest request, long actionUserId, CancellationToken ct = default);

        Task<StaffWalletsDashboardResponse> GetStaffWalletsAsync(string? portalType = null, string? status = null, CancellationToken ct = default);
        Task<StaffWalletStatementResponse?> GetStaffWalletStatementAsync(long salaryProfileId, int? month = null, int? year = null, string? transactionType = null, CancellationToken ct = default);
        Task<StaffWalletStatementResponse?> GetStaffWalletStatementByIdentityAsync(string portalType, long? portalUserId, string? email, int? month = null, int? year = null, string? transactionType = null, CancellationToken ct = default);
        Task<IEnumerable<MonthlyAccrualPreviewItemResponse>> PreviewMonthlyAccrualAsync(int month, int year, CancellationToken ct = default);
        Task<RunMonthlyAccrualResponse> RunMonthlyAccrualAsync(RunMonthlyAccrualRequest request, long actorUserId, CancellationToken ct = default);
        Task<StaffWalletTransactionResponse> RecordWalletAdjustmentAsync(long salaryProfileId, WalletAdjustmentRequest request, long actorUserId, CancellationToken ct = default);
        Task<PayrollScheduleResponse> GetPayrollScheduleAsync(CancellationToken ct = default);
        Task<PayrollScheduleResponse> UpdatePayrollScheduleAsync(UpdatePayrollScheduleRequest request, long actorUserId, CancellationToken ct = default);
    }
}
