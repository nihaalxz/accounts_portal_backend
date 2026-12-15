using System.Threading;
using System.Threading.Tasks;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface ISalesPortalWalletService
    {
        Task DebitHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken);
        Task CreditHeadWalletAsync(long headId, decimal amount, string reason, CancellationToken cancellationToken);

        Task DebitHeadWalletAsync(long headId, decimal amount, string reason, string? idempotencyKey, CancellationToken cancellationToken)
            => DebitHeadWalletAsync(headId, amount, reason, cancellationToken);

        Task CreditHeadWalletAsync(long headId, decimal amount, string reason, string? idempotencyKey, CancellationToken cancellationToken)
            => CreditHeadWalletAsync(headId, amount, reason, cancellationToken);
    }
}
