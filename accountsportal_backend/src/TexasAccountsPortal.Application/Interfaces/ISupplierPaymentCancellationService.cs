using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.SupplierPayments;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface ISupplierPaymentCancellationService
    {
        Task<SupplierPaymentCancellationResponse> CreateRequestAsync(
            CreateSupplierPaymentCancellationRequest request,
            long actorUserId,
            bool isMasterAccountant,
            CancellationToken ct = default);

        Task<IReadOnlyList<SupplierPaymentCancellationResponse>> GetByBookingAsync(
            string serviceType,
            string externalReference,
            string? documentNumber = null,
            CancellationToken ct = default);

        Task<SupplierPaymentCancellationListResponse> GetListAsync(
            string? status = "Pending",
            string? serviceType = null,
            string? search = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            int page = 1,
            int pageSize = 50,
            CancellationToken ct = default);

        Task<int> GetPendingCountAsync(CancellationToken ct = default);

        Task<SupplierPaymentCancellationResponse> ApproveAsync(
            long id,
            ReviewSupplierPaymentCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default);

        Task<SupplierPaymentCancellationResponse> RejectAsync(
            long id,
            ReviewSupplierPaymentCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default);
    }
}
