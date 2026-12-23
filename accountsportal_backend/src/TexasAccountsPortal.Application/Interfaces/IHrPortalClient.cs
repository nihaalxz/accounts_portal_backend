using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.Staff;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface IHrPortalClient
    {
        Task<IEnumerable<HrUserResponse>> GetHrUsersAsync(CancellationToken ct = default);
        Task SyncHrStaffAsync(string name, string email, string? password, string role, bool isActive, CancellationToken ct = default);
        Task UpdateHrUserStatusAsync(long id, bool isActive, CancellationToken ct = default);
        Task UpdateHrUserRoleAsync(long id, string role, CancellationToken ct = default);
        Task UpdateHrUserEmailAsync(long id, string newEmail, CancellationToken ct = default);
        Task UpdateHrUserPasswordAsync(long id, string newPassword, CancellationToken ct = default);

        Task<List<StaffLeaveRequestResponse>> GetStaffLeaveRequestsAsync(string portalType, long portalUserId, string? staffEmail, CancellationToken ct = default);
        Task<StaffLeaveRequestResponse> SubmitStaffLeaveRequestAsync(MultipartFormDataContent formData, CancellationToken ct = default);
        Task<StaffLeaveRequestResponse> CancelStaffLeaveRequestAsync(long id, string portalType, long portalUserId, string? staffEmail, CancellationToken ct = default);
        Task<(byte[] Bytes, string ContentType, string FileName)?> OpenLeaveProofAsync(long leaveId, long proofId, CancellationToken ct = default);
    }

    public record HrUserResponse(
        long Id,
        string Name,
        string Email,
        string Role,
        bool IsActive,
        DateTime? LastLoginAt,
        string? LastLoginIp,
        DateTime CreatedAt,
        DateTime? UpdatedAt
    );
}
