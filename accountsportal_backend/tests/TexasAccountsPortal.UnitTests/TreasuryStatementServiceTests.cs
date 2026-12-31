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
using TexasAccountsPortal.Infrastructure.Data;
using TexasAccountsPortal.Infrastructure.Services;
using Xunit;

namespace TexasAccountsPortal.UnitTests
{
    public class TreasuryStatementServiceTests
    {
        private static AccountsDbContext CreateDb()
        {
            var opts = new DbContextOptionsBuilder<AccountsDbContext>()
                .UseInMemoryDatabase("TreasuryStatement_" + Guid.NewGuid().ToString("N"))
                .Options;
            return new AccountsDbContext(opts);
        }

        [Fact]
        public async Task GetBankStatementAsync_Over1000ApprovedTransactions_ReturnsAllRowsAndMatchesCurrentBalance()
        {
            await using var db = CreateDb();
            var bank = new Bank
            {
                BankName = "TEXAS - KFH BANK",
                AccountNumber = "BH29AUBB00016475026001",
                CreatedBy = 1
            };
            bank.InitializeBalance(175.056m);

            // 1,100 approved transactions (> 1,000 cap) + 1 pending + 1 rejected
            decimal expectedCurrent = 175.056m;
            var baseTime = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

            for (int i = 1; i <= 1100; i++)
            {
                bool isDeposit = i % 3 != 0;
                decimal amt = isDeposit ? 12.345m : 5.125m;
                var tx = FinancialTransaction.Create(
                    transactionType: isDeposit ? FinancialTransactionType.Incoming : FinancialTransactionType.Outgoing,
                    amount: amt,
                    paymentMethod: PaymentMethod.Bank,
                    createdBy: 1,
                    sourceBankId: isDeposit ? null : 1L,
                    destinationBankId: isDeposit ? 1L : null,
                    description: $"Tx #{i}",
                    initialStatus: FinancialTransactionStatus.Approved);

                // Share same CreatedAt for pairs to verify Id tie-breaking
                typeof(FinancialTransaction).GetProperty("CreatedAt")!.SetValue(tx, baseTime.AddMinutes(i / 2));
                db.Transactions.Add(tx);

                if (isDeposit)
                {
                    bank.Credit(amt);
                    expectedCurrent += amt;
                }
                else
                {
                    bank.Debit(amt);
                    expectedCurrent -= amt;
                }
            }

            // Pending and rejected transactions that must NOT affect approved statement math
            db.Transactions.Add(FinancialTransaction.Create(
                FinancialTransactionType.Incoming, 999.000m, PaymentMethod.Bank, 1,
                destinationBankId: 1L, description: "Pending", initialStatus: FinancialTransactionStatus.Pending));
            db.Transactions.Add(FinancialTransaction.Create(
                FinancialTransactionType.Outgoing, 50.000m, PaymentMethod.Bank, 1,
                sourceBankId: 1L, description: "Rejected", initialStatus: FinancialTransactionStatus.Rejected));

            db.Banks.Add(bank);
            await db.SaveChangesAsync();

            var svc = new TreasuryStatementService(db, new TransactionPresentationMapper(db));
            var statement = await svc.GetBankStatementAsync(bank.Id);

            Assert.NotNull(statement);
            Assert.Equal("bank", statement!.EntityKind);
            Assert.Equal(1100, statement.TotalApprovedTransactions);
            Assert.Equal(1100, statement.Rows.Count);
            Assert.True(statement.IsReconciled);
            Assert.Equal(0m, statement.BalanceDiscrepancy);
            Assert.Equal(175.056m, statement.RecordedOpeningBalance);
            Assert.Equal(175.056m, statement.EffectiveOpeningBalance);
            Assert.Equal(expectedCurrent, statement.CurrentBalance);
            Assert.Equal(expectedCurrent, statement.ClosingBalance);
            Assert.Equal(expectedCurrent, statement.Rows[^1].RunningBalance);

            // Verify chronological ordering by (CreatedAt, Id) and exact running balance invariant row-by-row
            decimal running = statement.EffectiveOpeningBalance;
            for (int i = 0; i < statement.Rows.Count; i++)
            {
                var row = statement.Rows[i];
                running += row.Debit - row.Credit;
                Assert.Equal(running, row.RunningBalance);
                if (i > 0)
                {
                    var prev = statement.Rows[i - 1].Transaction;
                    Assert.True(
                        row.Transaction.CreatedAt > prev.CreatedAt ||
                        (row.Transaction.CreatedAt == prev.CreatedAt && row.Transaction.Id > prev.Id));
                }
            }
        }

        [Fact]
        public async Task GetAccountStatementAsync_HandlesSelfTransferAndReconciliationOffset()
        {
            await using var db = CreateDb();
            var account = new Account
            {
                Name = "CASH - DIPLOMATIC",
                Type = AccountType.Cash,
                LedgerType = LedgerType.Asset,
                CreatedBy = 1
            };
            account.InitializeBalance(164.200m);
            account.Credit(50.000m);
            account.ApplyBalanceCorrection(7.000m); // Simulates balance offset without a transaction row

            db.Accounts.Add(account);
            await db.SaveChangesAsync();

            var tx1 = FinancialTransaction.Create(
                FinancialTransactionType.Incoming, 50.000m, PaymentMethod.Cash, 1,
                destinationAccountId: account.Id, description: "Cash In", initialStatus: FinancialTransactionStatus.Approved);
            var selfTx = FinancialTransaction.Create(
                FinancialTransactionType.Contra, 15.000m, PaymentMethod.Cash, 1,
                sourceAccountId: account.Id, destinationAccountId: account.Id, description: "Self Transfer", initialStatus: FinancialTransactionStatus.Approved);

            db.Transactions.AddRange(tx1, selfTx);
            await db.SaveChangesAsync();

            var svc = new TreasuryStatementService(db, new TransactionPresentationMapper(db));
            var statement = await svc.GetAccountStatementAsync(account.Id);

            Assert.NotNull(statement);
            Assert.False(statement!.IsReconciled);
            Assert.Equal(7.000m, statement.BalanceDiscrepancy);
            Assert.Equal(164.200m, statement.RecordedOpeningBalance);
            Assert.Equal(171.200m, statement.EffectiveOpeningBalance);
            Assert.Equal(221.200m, statement.CurrentBalance);
            Assert.Equal(221.200m, statement.ClosingBalance);

            // Verify self-transfer preserves both debit and credit
            Assert.Equal(2, statement.Rows.Count);
            Assert.Equal(15.000m, statement.Rows[1].Debit);
            Assert.Equal(15.000m, statement.Rows[1].Credit);
            Assert.Equal(221.200m, statement.Rows[1].RunningBalance);
        }
    }
}
