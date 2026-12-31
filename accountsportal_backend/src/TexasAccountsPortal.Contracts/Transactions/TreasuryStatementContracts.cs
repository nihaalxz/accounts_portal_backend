using System.Collections.Generic;

namespace TexasAccountsPortal.Contracts.Transactions
{
    public record TreasuryStatementRowDto(
        TransactionResponse Transaction,
        decimal Debit,
        decimal Credit,
        decimal RunningBalance
    );

    public record TreasuryStatementResponse(
        long EntityId,
        string EntityKind,
        string EntityName,
        decimal RecordedOpeningBalance,
        decimal EffectiveOpeningBalance,
        decimal TotalDebits,
        decimal TotalCredits,
        decimal NetChange,
        decimal ClosingBalance,
        decimal CurrentBalance,
        decimal BalanceDiscrepancy,
        bool IsReconciled,
        int TotalApprovedTransactions,
        List<TreasuryStatementRowDto> Rows
    );
}
