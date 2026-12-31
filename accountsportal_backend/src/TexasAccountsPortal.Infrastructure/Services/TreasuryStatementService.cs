using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Transactions;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Infrastructure.Services
{
    /// <summary>
    /// Computes complete, unpaginated, self-reconciling bank and cash account statements using exact decimal arithmetic.
    /// </summary>
    public sealed class TreasuryStatementService : ITreasuryStatementService
    {
        private readonly IAccountsDbContext _dbContext;
        private readonly ITransactionPresentationMapper _presentationMapper;

        public TreasuryStatementService(
            IAccountsDbContext dbContext,
            ITransactionPresentationMapper presentationMapper)
        {
            _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            _presentationMapper = presentationMapper ?? throw new ArgumentNullException(nameof(presentationMapper));
        }

        public async Task<TreasuryStatementResponse?> GetBankStatementAsync(long bankId, CancellationToken ct = default)
        {
            var bank = await _dbContext.Banks
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == bankId, ct);

            if (bank == null) return null;

            var allTxs = await _dbContext.Transactions
                .AsNoTracking()
                .Where(t => t.Status == FinancialTransactionStatus.Approved
                            && (t.SourceBankId == bankId || t.DestinationBankId == bankId))
                .OrderBy(t => t.CreatedAt)
                .ThenBy(t => t.Id)
                .ToListAsync(ct);

            return await BuildStatementAsync(
                entityId: bank.Id,
                entityKind: "bank",
                entityName: bank.BankName,
                recordedOpeningBalance: bank.Balance,
                currentBalance: bank.CurrentBalance,
                transactions: allTxs,
                isDebitFn: t => t.DestinationBankId == bankId,
                isCreditFn: t => t.SourceBankId == bankId,
                ct: ct);
        }

        public async Task<TreasuryStatementResponse?> GetAccountStatementAsync(long accountId, CancellationToken ct = default)
        {
            var account = await _dbContext.Accounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == accountId, ct);

            if (account == null) return null;

            var allTxs = await _dbContext.Transactions
                .AsNoTracking()
                .Where(t => t.Status == FinancialTransactionStatus.Approved
                            && (t.SourceAccountId == accountId || t.DestinationAccountId == accountId))
                .OrderBy(t => t.CreatedAt)
                .ThenBy(t => t.Id)
                .ToListAsync(ct);

            return await BuildStatementAsync(
                entityId: account.Id,
                entityKind: "account",
                entityName: account.Name,
                recordedOpeningBalance: account.Balance,
                currentBalance: account.CurrentBalance,
                transactions: allTxs,
                isDebitFn: t => t.DestinationAccountId == accountId,
                isCreditFn: t => t.SourceAccountId == accountId,
                ct: ct);
        }

        private async Task<TreasuryStatementResponse> BuildStatementAsync(
            long entityId,
            string entityKind,
            string entityName,
            decimal recordedOpeningBalance,
            decimal currentBalance,
            List<FinancialTransaction> transactions,
            Func<FinancialTransaction, bool> isDebitFn,
            Func<FinancialTransaction, bool> isCreditFn,
            CancellationToken ct)
        {
            var mappedList = transactions.Count > 0
                ? await _presentationMapper.MapToResponsesAsync(transactions, includeGl: false, ct: ct)
                : new List<TransactionResponse>();
            var mappedById = mappedList.ToDictionary(m => m.Id, m => m);

            decimal totalDebits = 0m;
            decimal totalCredits = 0m;

            foreach (var tx in transactions)
            {
                if (isDebitFn(tx)) totalDebits += tx.Amount;
                if (isCreditFn(tx)) totalCredits += tx.Amount;
            }

            decimal netChange = totalDebits - totalCredits;
            decimal balanceDiscrepancy = currentBalance - (recordedOpeningBalance + netChange);
            bool isReconciled = balanceDiscrepancy == 0m;
            decimal effectiveOpeningBalance = isReconciled
                ? recordedOpeningBalance
                : currentBalance - netChange;

            decimal runningBal = effectiveOpeningBalance;
            var rows = new List<TreasuryStatementRowDto>(transactions.Count);

            foreach (var tx in transactions)
            {
                decimal debit = isDebitFn(tx) ? tx.Amount : 0m;
                decimal credit = isCreditFn(tx) ? tx.Amount : 0m;
                runningBal += debit - credit;

                if (mappedById.TryGetValue(tx.Id, out var dto))
                {
                    rows.Add(new TreasuryStatementRowDto(dto, debit, credit, runningBal));
                }
            }

            return new TreasuryStatementResponse(
                EntityId: entityId,
                EntityKind: entityKind,
                EntityName: entityName,
                RecordedOpeningBalance: recordedOpeningBalance,
                EffectiveOpeningBalance: effectiveOpeningBalance,
                TotalDebits: totalDebits,
                TotalCredits: totalCredits,
                NetChange: netChange,
                ClosingBalance: runningBal,
                CurrentBalance: currentBalance,
                BalanceDiscrepancy: balanceDiscrepancy,
                IsReconciled: isReconciled,
                TotalApprovedTransactions: transactions.Count,
                Rows: rows
            );
        }
    }
}
