using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.Transactions;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface ITreasuryStatementService
    {
        Task<TreasuryStatementResponse?> GetBankStatementAsync(long bankId, CancellationToken ct = default);
        Task<TreasuryStatementResponse?> GetAccountStatementAsync(long accountId, CancellationToken ct = default);
    }
}
