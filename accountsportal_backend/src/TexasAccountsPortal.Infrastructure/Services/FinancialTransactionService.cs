using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class FinancialTransactionService : IFinancialTransactionService
    {
        private readonly IAccountsDbContext _db;
        private readonly ISalesPortalClient _salesPortalClient;

        public FinancialTransactionService(
            IAccountsDbContext db,
            ISalesPortalClient salesPortalClient)
        {
            _db = db;
            _salesPortalClient = salesPortalClient;
        }

        public Task CreateTransferTransactionsAsync(
            string transferReference,
            PartyReference debitParty,
            PartyReference creditParty,
            decimal amount,
            long actorUserId,
            CancellationToken cancellationToken)
            => CreateTransferTransactionsAsync(
                transferReference,
                debitParty,
                creditParty,
                amount,
                actorUserId,
                Journal.EntryModeTransfer,
                note: null,
                cancellationToken);

        public async Task CreateTransferTransactionsAsync(
            string transferReference,
            PartyReference debitParty,
            PartyReference creditParty,
            decimal amount,
            long actorUserId,
            string entryMode,
            string? note,
            CancellationToken cancellationToken)
        {
            var debit = await GetPartyInfoAsync(debitParty, cancellationToken);
            var credit = await GetPartyInfoAsync(creditParty, cancellationToken);
            var memoSuffix = string.IsNullOrWhiteSpace(note) ? string.Empty : $" - {note.Trim()}";
            var normalizedMode = Journal.NormalizeEntryMode(entryMode);

            bool debitIsTreasury = IsTreasuryParty(debitParty.PartyType);
            bool creditIsTreasury = IsTreasuryParty(creditParty.PartyType);

            if (normalizedMode == Journal.EntryModeTransfer)
            {
                if (debitIsTreasury && creditIsTreasury)
                {
                    var contraTx = FinancialTransaction.Create(
                        transactionType: FinancialTransactionType.Contra,
                        amount: amount,
                        paymentMethod: debitParty.PartyType == PartyType.Bank ? PaymentMethod.Bank : PaymentMethod.Cash,
                        createdBy: actorUserId,
                        sourceAccountId: debit.AccountId,
                        destinationAccountId: credit.AccountId,
                        sourceBankId: debit.BankId,
                        destinationBankId: credit.BankId,
                        referenceType: TransactionReferenceType.Transfer,
                        referenceId: transferReference,
                        description: $"Journal Entry Transfer {debit.Name} to {credit.Name}{memoSuffix}",
                        initialStatus: FinancialTransactionStatus.Pending
                    );
                    contraTx.BalanceAfter = credit.BalanceAfter;
                    contraTx.Approve(actorUserId);
                    _db.Add(contraTx);
                    return;
                }

                if (debitIsTreasury)
                {
                    var outgoingTx = FinancialTransaction.Create(
                        transactionType: FinancialTransactionType.Outgoing,
                        amount: amount,
                        paymentMethod: debitParty.PartyType == PartyType.Bank ? PaymentMethod.Bank : PaymentMethod.Cash,
                        createdBy: actorUserId,
                        sourceAccountId: debit.AccountId,
                        sourceBankId: debit.BankId,
                        referenceType: TransactionReferenceType.Transfer,
                        referenceId: transferReference,
                        description: $"Journal Entry Transfer from {debit.Name} to {credit.Name}{memoSuffix}",
                        supplierId: credit.SupplierId,
                        supplierName: credit.SupplierName,
                        recipientType: credit.RecipientType,
                        recipientId: creditParty.PartyId,
                        initialStatus: FinancialTransactionStatus.Pending
                    );
                    outgoingTx.BalanceAfter = debit.BalanceAfter;
                    outgoingTx.Approve(actorUserId);
                    _db.Add(outgoingTx);
                    return;
                }

                if (creditIsTreasury)
                {
                    var incomingTx = FinancialTransaction.Create(
                        transactionType: FinancialTransactionType.Incoming,
                        amount: amount,
                        paymentMethod: creditParty.PartyType == PartyType.Bank ? PaymentMethod.Bank : PaymentMethod.Cash,
                        createdBy: actorUserId,
                        destinationAccountId: credit.AccountId,
                        destinationBankId: credit.BankId,
                        referenceType: TransactionReferenceType.Transfer,
                        referenceId: transferReference,
                        description: $"Journal Entry Transfer from {debit.Name} to {credit.Name}{memoSuffix}",
                        supplierId: debit.SupplierId,
                        supplierName: debit.SupplierName,
                        recipientType: debit.RecipientType,
                        recipientId: debitParty.PartyId,
                        initialStatus: FinancialTransactionStatus.Pending
                    );
                    incomingTx.BalanceAfter = credit.BalanceAfter;
                    incomingTx.Approve(actorUserId);
                    _db.Add(incomingTx);
                    return;
                }

                // Standard Party -> Party: create debit and credit wallet transaction legs
                var debitTx = FinancialTransaction.Create(
                    transactionType: FinancialTransactionType.WalletDebit,
                    amount: amount,
                    paymentMethod: PaymentMethod.Wallet,
                    createdBy: actorUserId,
                    referenceType: TransactionReferenceType.Transfer,
                    referenceId: transferReference,
                    description: $"Journal Entry Debit to {credit.Name}{memoSuffix}",
                    supplierId: debit.SupplierId,
                    supplierName: debit.SupplierName,
                    recipientType: debit.RecipientType,
                    recipientId: debitParty.PartyId,
                    initialStatus: FinancialTransactionStatus.Approved
                );

                _db.Add(debitTx);

                var creditTx = FinancialTransaction.Create(
                    transactionType: FinancialTransactionType.Incoming,
                    amount: amount,
                    paymentMethod: PaymentMethod.Wallet,
                    createdBy: actorUserId,
                    referenceType: TransactionReferenceType.Transfer,
                    referenceId: transferReference,
                    description: $"Journal Entry Credit from {debit.Name}{memoSuffix}",
                    supplierId: credit.SupplierId,
                    supplierName: credit.SupplierName,
                    recipientType: credit.RecipientType,
                    recipientId: creditParty.PartyId,
                    initialStatus: FinancialTransactionStatus.Approved
                );

                _db.Add(creditTx);
                return;
            }

            // Cross-perspective Supplier <-> Customer/Agent direct settlement or reversal:
            // Both legs move in the same direction (Incoming for DirectSettlement, WalletDebit for DirectReversal).
            var txType = normalizedMode == Journal.EntryModeDirectSettlement
                ? FinancialTransactionType.Incoming
                : FinancialTransactionType.WalletDebit;
            var actionLabel = normalizedMode == Journal.EntryModeDirectSettlement
                ? "Direct Settlement Credit"
                : "Direct Settlement Reversal";

            var firstLeg = FinancialTransaction.Create(
                transactionType: txType,
                amount: amount,
                paymentMethod: PaymentMethod.Wallet,
                createdBy: actorUserId,
                referenceType: TransactionReferenceType.Transfer,
                referenceId: transferReference,
                description: $"Journal Entry {actionLabel} ({FormatPartyRole(creditParty.PartyType)}: {credit.Name}){memoSuffix}",
                supplierId: debit.SupplierId,
                supplierName: debit.SupplierName,
                recipientType: debit.RecipientType,
                recipientId: debitParty.PartyId,
                initialStatus: FinancialTransactionStatus.Approved
            );
            _db.Add(firstLeg);

            var secondLeg = FinancialTransaction.Create(
                transactionType: txType,
                amount: amount,
                paymentMethod: PaymentMethod.Wallet,
                createdBy: actorUserId,
                referenceType: TransactionReferenceType.Transfer,
                referenceId: transferReference,
                description: $"Journal Entry {actionLabel} ({FormatPartyRole(debitParty.PartyType)}: {debit.Name}){memoSuffix}",
                supplierId: credit.SupplierId,
                supplierName: credit.SupplierName,
                recipientType: credit.RecipientType,
                recipientId: creditParty.PartyId,
                initialStatus: FinancialTransactionStatus.Approved
            );
            _db.Add(secondLeg);
        }

        private static string FormatPartyRole(PartyType partyType) => partyType switch
        {
            PartyType.Head => "Head",
            PartyType.Agent => "Agent",
            PartyType.Supplier => "Supplier",
            _ => partyType.ToString()
        };

        private static bool IsTreasuryParty(PartyType partyType) =>
            partyType == PartyType.Bank || partyType == PartyType.Cash;

        private sealed record PartyTxInfo(
            string Name,
            long? BankId,
            long? AccountId,
            decimal? BalanceAfter,
            RecipientType? RecipientType,
            long? SupplierId,
            string? SupplierName);

        private async Task<PartyTxInfo> GetPartyInfoAsync(PartyReference party, CancellationToken cancellationToken)
        {
            switch (party.PartyType)
            {
                case PartyType.Agent:
                    var agent = await _db.Agents.FirstOrDefaultAsync(a => a.Id == party.PartyId, cancellationToken);
                    if (agent == null)
                        throw new KeyNotFoundException($"Agent with ID {party.PartyId} not found.");
                    return new PartyTxInfo(agent.GetFullName(), null, null, null, RecipientType.Agent, null, null);

                case PartyType.Supplier:
                    var supplier = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == party.PartyId, cancellationToken);
                    if (supplier == null)
                        throw new KeyNotFoundException($"Supplier with ID {party.PartyId} not found.");
                    return new PartyTxInfo(supplier.Name, null, null, null, RecipientType.Supplier, supplier.Id, supplier.Name);

                case PartyType.Head:
                    var head = await _salesPortalClient.GetHeadByIdAsync(party.PartyId, cancellationToken);
                    if (head == null)
                        throw new KeyNotFoundException($"Customer Head with ID {party.PartyId} not found on Sales Portal.");
                    return new PartyTxInfo($"{head.FirstName} {head.LastName}".Trim(), null, null, null, RecipientType.Head, null, null);

                case PartyType.Bank:
                    var bank = await _db.Banks.FirstOrDefaultAsync(b => b.Id == party.PartyId, cancellationToken);
                    if (bank == null)
                        throw new KeyNotFoundException($"Bank account with ID {party.PartyId} not found.");
                    return new PartyTxInfo(bank.BankName, bank.Id, null, bank.CurrentBalance, null, null, null);

                case PartyType.Cash:
                    var account = await _db.Accounts.FirstOrDefaultAsync(a => a.Id == party.PartyId, cancellationToken);
                    if (account == null)
                        throw new KeyNotFoundException($"Cash account with ID {party.PartyId} not found.");
                    return new PartyTxInfo(account.Name, null, account.Id, account.CurrentBalance, null, null, null);

                default:
                    throw new ArgumentException($"Unsupported party type: {party.PartyType}");
            }
        }
    }
}
