using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface IHrPortalClient
    {
        Task<IEnumerable<HrUserResponse>> GetHrUsersAsync(CancellationToken ct = default);
        Task SyncHrStaffAsync(string name, string email, string? password, string role, bool isActive, CancellationToken ct = default);
        Task UpdateHrUserStatusAsync(long id, bool isActive, CancellationToken ct = default);
        Task UpdateHrUserRoleAsync(long id, string role, CancellationToken ct = default);
        Task UpdateHrUserEmailAsync(long id, string newEmail, CancellationToken ct = default);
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
