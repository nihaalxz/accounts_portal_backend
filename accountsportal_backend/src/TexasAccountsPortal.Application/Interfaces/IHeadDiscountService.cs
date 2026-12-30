using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.HeadDiscounts;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface IHeadDiscountService
    {
        Task<HeadDiscountResponse> CreateAsync(
            CreateHeadDiscountRequest request,
            long actorUserId,
            string? idempotencyKey,
            CancellationToken ct = default);

        Task<IEnumerable<HeadDiscountResponse>> GetListAsync(
            string? status = null,
            string? recipientType = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            int? page = null,
            int? pageSize = null,
            CancellationToken ct = default);

        Task<HeadDiscountResponse?> GetByIdAsync(long id, CancellationToken ct = default);

        Task<HeadDiscountResponse> ApproveAsync(
            long id,
            long actorUserId,
            string? idempotencyKey,
            string? rowVersion,
            CancellationToken ct = default);

        Task<HeadDiscountResponse> RejectAsync(
            long id,
            long actorUserId,
            string? reason,
            CancellationToken ct = default);
    }
}
