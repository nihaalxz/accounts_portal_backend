using System.Threading;
using System.Threading.Tasks;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface ILocalWalletService
    {
        Task DebitAgentWalletAsync(long agentId, decimal amount, CancellationToken cancellationToken);
        Task CreditAgentWalletAsync(long agentId, decimal amount, CancellationToken cancellationToken);
        Task DebitSupplierWalletAsync(long supplierId, decimal amount, CancellationToken cancellationToken);
        Task CreditSupplierWalletAsync(long supplierId, decimal amount, CancellationToken cancellationToken);
        Task DebitBankBalanceAsync(long bankId, decimal amount, CancellationToken cancellationToken);
        Task CreditBankBalanceAsync(long bankId, decimal amount, CancellationToken cancellationToken);
        Task DebitCashAccountBalanceAsync(long accountId, decimal amount, CancellationToken cancellationToken);
        Task CreditCashAccountBalanceAsync(long accountId, decimal amount, CancellationToken cancellationToken);
    }
}
