using System;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.DealCancellations;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface IDealCancellationService
    {
        Task<DealCancellationResponse> CreateRequestAsync(
            CreateDealCancellationRequest request,
            long actorUserId,
            bool isMasterAccountant,
            CancellationToken ct = default);

        Task<DealCancellationResponse?> GetByEntityAsync(
            string serviceType,
            long entityId,
            CancellationToken ct = default);

        Task<DealCancellationListResponse> GetListAsync(
            string? status = "Pending",
            string? serviceType = null,
            string? search = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            int page = 1,
            int pageSize = 50,
            CancellationToken ct = default);

        Task<int> GetPendingCountAsync(CancellationToken ct = default);

        Task<DealCancellationResponse> ApproveAsync(
            long id,
            ReviewDealCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default);

        Task<DealCancellationResponse> RejectAsync(
            long id,
            ReviewDealCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default);
    }
}
