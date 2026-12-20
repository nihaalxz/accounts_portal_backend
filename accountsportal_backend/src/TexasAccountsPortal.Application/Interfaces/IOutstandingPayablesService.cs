using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.Expenses;
using TexasAccountsPortal.Contracts.OutstandingPayables;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface IOutstandingPayablesService
    {
        Task<OutstandingPayablesOverviewResponse> GetOverviewAsync(
            string? type = null,
            string? status = null,
            string? search = null,
            bool includeSettled = true,
            CancellationToken cancellationToken = default);

        Task<OutstandingPayableDetailResponse?> GetDetailAsync(
            long expenseHeaderId,
            CancellationToken cancellationToken = default);

        Task<OutstandingPayableItemResponse> UpsertProfileAsync(
            long expenseHeaderId,
            UpsertOutstandingPayableRequest request,
            long actorUserId,
            CancellationToken cancellationToken = default);

        Task<OutstandingPayableItemResponse> AdjustDueAsync(
            long expenseHeaderId,
            AdjustOutstandingPayableDueRequest request,
            long actorUserId,
            CancellationToken cancellationToken = default);

        Task<ExpenseResponse> RecordPaymentAsync(
            long expenseHeaderId,
            PayOutstandingPayableRequest request,
            long actorUserId,
            string correlationId,
            CancellationToken cancellationToken = default);
    }
}
