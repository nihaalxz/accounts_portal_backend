using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

using TexasAccountsPortal.Contracts.Notifications;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class LocalWalletService : ILocalWalletService
    {
        private readonly IAccountsDbContext _db;
        private readonly IWalletNotificationService _walletNotificationService;

        public LocalWalletService(
            IAccountsDbContext db,
            IWalletNotificationService walletNotificationService)
        {
            _db = db;
            _walletNotificationService = walletNotificationService;
        }

        public async Task DebitAgentWalletAsync(long agentId, decimal amount, CancellationToken cancellationToken)
        {
            var agent = await _db.Agents.FirstOrDefaultAsync(x => x.Id == agentId, cancellationToken);
            if (agent == null)
                throw new KeyNotFoundException($"Agent with ID {agentId} not found.");

            agent.DebitWallet(amount);

            await _walletNotificationService.PublishWalletChangedAsync(
                referenceType: ReferenceTypes.WalletTransfer,
                referenceId: agentId.ToString(),
                ownerId: agentId,
                ownerType: "agent",
                cancellationToken: cancellationToken);
        }

        public async Task CreditAgentWalletAsync(long agentId, decimal amount, CancellationToken cancellationToken)
        {
            var agent = await _db.Agents.FirstOrDefaultAsync(x => x.Id == agentId, cancellationToken);
            if (agent == null)
                throw new KeyNotFoundException($"Agent with ID {agentId} not found.");

            agent.CreditWallet(amount);

            await _walletNotificationService.PublishWalletChangedAsync(
                referenceType: ReferenceTypes.WalletTransfer,
                referenceId: agentId.ToString(),
                ownerId: agentId,
                ownerType: "agent",
                cancellationToken: cancellationToken);
        }

        public async Task DebitSupplierWalletAsync(long supplierId, decimal amount, CancellationToken cancellationToken)
        {
            var supplier = await _db.Suppliers.FirstOrDefaultAsync(x => x.Id == supplierId, cancellationToken);
            if (supplier == null)
                throw new KeyNotFoundException($"Supplier with ID {supplierId} not found.");

            supplier.DebitWallet(amount);

            await _walletNotificationService.PublishWalletChangedAsync(
                referenceType: ReferenceTypes.WalletTransfer,
                referenceId: supplierId.ToString(),
                ownerId: supplierId,
                ownerType: "supplier",
                cancellationToken: cancellationToken);
        }

        public async Task CreditSupplierWalletAsync(long supplierId, decimal amount, CancellationToken cancellationToken)
        {
            var supplier = await _db.Suppliers.FirstOrDefaultAsync(x => x.Id == supplierId, cancellationToken);
            if (supplier == null)
                throw new KeyNotFoundException($"Supplier with ID {supplierId} not found.");

            supplier.CreditWallet(amount);

            await _walletNotificationService.PublishWalletChangedAsync(
                referenceType: ReferenceTypes.WalletTransfer,
                referenceId: supplierId.ToString(),
                ownerId: supplierId,
                ownerType: "supplier",
                cancellationToken: cancellationToken);
        }

        public async Task DebitBankBalanceAsync(long bankId, decimal amount, CancellationToken cancellationToken)
        {
            var bank = await GetActiveBankAsync(bankId, cancellationToken);
            bank.Debit(amount);
        }

        public async Task CreditBankBalanceAsync(long bankId, decimal amount, CancellationToken cancellationToken)
        {
            var bank = await GetActiveBankAsync(bankId, cancellationToken);
            bank.Credit(amount);
        }

        public async Task DebitCashAccountBalanceAsync(long accountId, decimal amount, CancellationToken cancellationToken)
        {
            var account = await GetActiveCashAccountAsync(accountId, cancellationToken);
            account.Debit(amount);
        }

        public async Task CreditCashAccountBalanceAsync(long accountId, decimal amount, CancellationToken cancellationToken)
        {
            var account = await GetActiveCashAccountAsync(accountId, cancellationToken);
            account.Credit(amount);
        }

        private async Task<Bank> GetActiveBankAsync(long bankId, CancellationToken cancellationToken)
        {
            var bank = await _db.Banks.FirstOrDefaultAsync(x => x.Id == bankId, cancellationToken);
            if (bank == null)
                throw new KeyNotFoundException($"Bank account with ID {bankId} not found.");
            if (!bank.IsActive)
                throw new InvalidOperationException($"Bank account '{bank.BankName}' is inactive.");
            return bank;
        }

        private async Task<Account> GetActiveCashAccountAsync(long accountId, CancellationToken cancellationToken)
        {
            var account = await _db.Accounts.FirstOrDefaultAsync(x => x.Id == accountId, cancellationToken);
            if (account == null)
                throw new KeyNotFoundException($"Cash account with ID {accountId} not found.");
            if (!account.IsActive)
                throw new InvalidOperationException($"Cash account '{account.Name}' is inactive.");
            if (account.Type != AccountType.Cash)
                throw new InvalidOperationException($"Account '{account.Name}' is not a cash account.");
            return account;
        }
    }
}
