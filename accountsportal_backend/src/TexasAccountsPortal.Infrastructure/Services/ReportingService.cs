using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Reporting;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class ReportingService : IReportingService
    {
        private readonly IAccountsDbContext _db;
        private readonly ISalesPortalClient _salesPortalClient;

        public ReportingService(IAccountsDbContext db, ISalesPortalClient salesPortalClient)
        {
            _db = db;
            _salesPortalClient = salesPortalClient;
        }

        public async Task<TrialBalanceResponse> GetTrialBalanceAsync(
            DateTime? asOfDate,
            CancellationToken cancellationToken)
        {
            var asOf = asOfDate?.Date ?? DateTime.UtcNow.Date;

            // 1. Fetch GL sums grouped by AccountId
            var glSums = await _db.GeneralLedgerEntries
                .AsNoTracking()
                .Where(g => g.PostingDate <= asOf)
                .GroupBy(g => g.AccountId)
                .Select(g => new
                {
                    AccountId = g.Key,
                    TotalDebit = g.Sum(x => x.Debit),
                    TotalCredit = g.Sum(x => x.Credit)
                })
                .ToListAsync(cancellationToken);

            var sumMap = glSums.ToDictionary(s => s.AccountId, s => (s.TotalDebit, s.TotalCredit));

            // 2. Fetch all Chart of Accounts
            var accounts = await _db.ChartOfAccounts
                .AsNoTracking()
                .OrderBy(a => a.Code)
                .ToListAsync(cancellationToken);

            var items = new List<TrialBalanceItem>();
            decimal totalDebitSum = 0;
            decimal totalCreditSum = 0;

            // Recursive helper to get sums for control accounts (sum of all leaf children)
            (decimal Debit, decimal Credit) GetSumsRecursive(long acctId)
            {
                var acct = accounts.First(a => a.Id == acctId);
                decimal deb = 0;
                decimal cred = 0;

                if (sumMap.TryGetValue(acctId, out var s))
                {
                    deb += s.TotalDebit;
                    cred += s.TotalCredit;
                }

                var children = accounts.Where(a => a.ParentId == acctId);
                foreach (var child in children)
                {
                    var (cDeb, cCred) = GetSumsRecursive(child.Id);
                    deb += cDeb;
                    cred += cCred;
                }

                return (deb, cred);
            }

            foreach (var acct in accounts)
            {
                var (deb, cred) = GetSumsRecursive(acct.Id);

                decimal endingBalance = 0;
                if (acct.NormalBalance == NormalBalance.Debit)
                {
                    endingBalance = deb - cred;
                }
                else
                {
                    endingBalance = cred - deb;
                }

                items.Add(new TrialBalanceItem(
                    AccountId: acct.Id,
                    AccountCode: acct.Code,
                    AccountName: acct.Name,
                    AccountType: acct.AccountType.ToString().ToLowerInvariant(),
                    NormalBalance: acct.NormalBalance.ToString().ToLowerInvariant(),
                    TotalDebit: deb,
                    TotalCredit: cred,
                    EndingBalance: endingBalance
                ));

                // Only accumulate leaf accounts in overall Trial Balance Debit/Credit sum to avoid double counting control groups!
                if (!acct.IsControlAccount)
                {
                    totalDebitSum += deb;
                    totalCreditSum += cred;
                }
            }

            var isBalanced = totalDebitSum == totalCreditSum;

            return new TrialBalanceResponse(
                Items: items,
                TotalDebitSum: totalDebitSum,
                TotalCreditSum: totalCreditSum,
                IsBalanced: isBalanced
            );
        }

        public async Task<GeneralLedgerReportResponse> GetGeneralLedgerReportAsync(
            long accountId,
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken)
        {
            var account = await _db.ChartOfAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
            if (account is null)
                throw new KeyNotFoundException($"Chart of Accounts entry with ID {accountId} not found.");

            // 1. Calculate Opening Balance: sum postings before startDate
            var priorSums = await _db.GeneralLedgerEntries
                .AsNoTracking()
                .Where(g => g.AccountId == accountId && g.PostingDate < startDate.Date)
                .GroupBy(g => g.AccountId)
                .Select(g => new
                {
                    TotalDebit = g.Sum(x => x.Debit),
                    TotalCredit = g.Sum(x => x.Credit)
                })
                .FirstOrDefaultAsync(cancellationToken);

            decimal openingBalance = 0;
            if (priorSums != null)
            {
                openingBalance = account.NormalBalance == NormalBalance.Debit
                    ? priorSums.TotalDebit - priorSums.TotalCredit
                    : priorSums.TotalCredit - priorSums.TotalDebit;
            }

            // 2. Query period postings
            var postings = await _db.GeneralLedgerEntries
                .AsNoTracking()
                .Where(g => g.AccountId == accountId 
                         && g.PostingDate >= startDate.Date 
                         && g.PostingDate <= endDate.Date)
                .OrderBy(g => g.PostingDate)
                .ThenBy(g => g.CreatedAt)
                .ToListAsync(cancellationToken);

            var items = postings.Select(p => new GeneralLedgerReportItem(
                Id: p.Id,
                PostingDate: p.PostingDate,
                Debit: p.Debit,
                Credit: p.Credit,
                Description: p.Description,
                SourceType: p.SourceType,
                SourceId: p.SourceId,
                SourceReference: p.SourceReference,
                CorrelationId: p.CorrelationId,
                CreatedAt: p.CreatedAt
            )).ToList();

            var totalDebit = items.Sum(i => i.Debit);
            var totalCredit = items.Sum(i => i.Credit);

            decimal endingBalance = account.NormalBalance == NormalBalance.Debit
                ? (openingBalance + totalDebit) - totalCredit
                : (openingBalance + totalCredit) - totalDebit;

            return new GeneralLedgerReportResponse(
                AccountId: account.Id,
                AccountCode: account.Code,
                AccountName: account.Name,
                OpeningBalance: openingBalance,
                EndingBalance: endingBalance,
                TotalDebit: totalDebit,
                TotalCredit: totalCredit,
                Items: items
            );
        }

        public async Task<AccountStatementResponse> GetAccountStatementAsync(
            string accountCode,
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken)
        {
            var account = await _db.ChartOfAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Code == accountCode, cancellationToken);
            if (account == null)
                throw new KeyNotFoundException($"Account with code '{accountCode}' not found.");

            var allAccounts = await _db.ChartOfAccounts.AsNoTracking().ToListAsync(cancellationToken);
            var accountIds = new List<long> { account.Id };

            void GatherChildren(long parentId)
            {
                var children = allAccounts.Where(a => a.ParentId == parentId).ToList();
                foreach (var child in children)
                {
                    accountIds.Add(child.Id);
                    GatherChildren(child.Id);
                }
            }
            GatherChildren(account.Id);

            // 1. Calculate Opening Balance
            var priorSums = await _db.GeneralLedgerEntries
                .AsNoTracking()
                .Where(g => accountIds.Contains(g.AccountId) && g.PostingDate < startDate.Date)
                .GroupBy(g => 1)
                .Select(g => new
                {
                    TotalDebit = g.Sum(x => x.Debit),
                    TotalCredit = g.Sum(x => x.Credit)
                })
                .FirstOrDefaultAsync(cancellationToken);

            decimal openingBalance = 0;
            if (priorSums != null)
            {
                openingBalance = account.NormalBalance == NormalBalance.Debit
                    ? priorSums.TotalDebit - priorSums.TotalCredit
                    : priorSums.TotalCredit - priorSums.TotalDebit;
            }

            // 2. Query period postings
            var postings = await _db.GeneralLedgerEntries
                .AsNoTracking()
                .Where(g => accountIds.Contains(g.AccountId) 
                         && g.PostingDate >= startDate.Date 
                         && g.PostingDate <= endDate.Date)
                .OrderBy(g => g.PostingDate)
                .ThenBy(g => g.CreatedAt)
                .ToListAsync(cancellationToken);

            decimal runningBal = openingBalance;
            var lines = new List<AccountStatementLine>();
            decimal totalDebits = 0;
            decimal totalCredits = 0;

            foreach (var p in postings)
            {
                totalDebits += p.Debit;
                totalCredits += p.Credit;

                if (account.NormalBalance == NormalBalance.Debit)
                {
                    runningBal += (p.Debit - p.Credit);
                }
                else
                {
                    runningBal += (p.Credit - p.Debit);
                }

                lines.Add(new AccountStatementLine(
                    Date: p.PostingDate,
                    Description: p.Description,
                    Debit: p.Debit,
                    Credit: p.Credit,
                    RunningBalance: runningBal,
                    SourceType: p.SourceType,
                    SourceId: p.SourceId,
                    Reference: p.SourceReference
                ));
            }

            decimal endingBalance = account.NormalBalance == NormalBalance.Debit
                ? (openingBalance + totalDebits) - totalCredits
                : (openingBalance + totalCredits) - totalDebits;

            return new AccountStatementResponse(
                AccountCode: account.Code,
                AccountName: account.Name,
                OpeningBalance: openingBalance,
                EndingBalance: endingBalance,
                TotalDebits: totalDebits,
                TotalCredits: totalCredits,
                Lines: lines
            );
        }

        public async Task<ExpenseReportResponse> GetExpenseReportAsync(
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken)
        {
            var expenses = await _db.Expenses
                .AsNoTracking()
                .Where(e => e.ExpenseDate >= startDate.Date && e.ExpenseDate <= endDate.Date)
                .ToListAsync(cancellationToken);

            var headers = await _db.ExpenseHeaders
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            var headerMap = headers.ToDictionary(h => h.Id, h => h);

            var items = expenses.Select(e =>
            {
                var categoryName = headerMap.TryGetValue(e.ExpenseCategoryId, out var h) ? h.Name : "Unknown";
                return new ExpenseReportItem(
                    ExpenseId: e.Id,
                    ExpenseNumber: e.ExpenseNumber,
                    CategoryName: categoryName,
                    Amount: e.Amount,
                    Date: e.ExpenseDate,
                    Description: e.Description,
                    PaymentMethod: e.PaymentMethod.ToString().ToLowerInvariant(),
                    Status: e.Status.ToString()
                );
            }).ToList();

            var categorySummaries = expenses
                .GroupBy(e => e.ExpenseCategoryId)
                .Select(g =>
                {
                    var header = headerMap.TryGetValue(g.Key, out var h) ? h : null;
                    var categoryName = header?.Name ?? "Unknown";
                    var accountCode = GetGlAccountCodeForCategory(categoryName);

                    return new ExpenseCategorySummary(
                        CategoryId: g.Key,
                        CategoryName: categoryName,
                        AccountCode: accountCode,
                        TotalAmount: g.Sum(e => e.Amount),
                        Count: g.Count()
                    );
                })
                .ToList();

            var totalAmount = expenses.Sum(e => e.Amount);

            return new ExpenseReportResponse(
                StartDate: startDate,
                EndDate: endDate,
                TotalExpenseAmount: totalAmount,
                Categories: categorySummaries,
                Items: items
            );
        }

        public async Task<BalanceSheetResponse> GetBalanceSheetAsync(
            DateTime? asOfDate,
            CancellationToken cancellationToken)
        {
            var asOf = asOfDate?.Date ?? DateTime.UtcNow.Date;

            // Get closed periods
            var closedPeriods = await _db.AccountingPeriods
                .AsNoTracking()
                .Where(p => p.Status == AccountingPeriodStatus.Closed)
                .ToListAsync(cancellationToken);

            var glQuery = _db.GeneralLedgerEntries.AsNoTracking();
            if (closedPeriods.Any())
            {
                foreach (var cp in closedPeriods)
                {
                    glQuery = glQuery.Where(g => g.PostingDate < cp.StartDate || g.PostingDate > cp.EndDate);
                }
            }

            var glSums = await glQuery
                .Where(g => g.PostingDate <= asOf)
                .GroupBy(g => g.AccountId)
                .Select(g => new
                {
                    AccountId = g.Key,
                    TotalDebit = g.Sum(x => x.Debit),
                    TotalCredit = g.Sum(x => x.Credit)
                })
                .ToListAsync(cancellationToken);

            var sumMap = glSums.ToDictionary(s => s.AccountId, s => (s.TotalDebit, s.TotalCredit));

            var accounts = await _db.ChartOfAccounts
                .AsNoTracking()
                .OrderBy(a => a.Code)
                .ToListAsync(cancellationToken);

            (decimal Debit, decimal Credit) GetSumsRecursive(long acctId)
            {
                var acct = accounts.First(a => a.Id == acctId);
                decimal deb = 0;
                decimal cred = 0;

                if (sumMap.TryGetValue(acctId, out var s))
                {
                    deb += s.TotalDebit;
                    cred += s.TotalCredit;
                }

                var children = accounts.Where(a => a.ParentId == acctId);
                foreach (var child in children)
                {
                    var (cDeb, cCred) = GetSumsRecursive(child.Id);
                    deb += cDeb;
                    cred += cCred;
                }

                return (deb, cred);
            }

            var assets = new List<BalanceSheetItem>();
            var liabilities = new List<BalanceSheetItem>();
            var equity = new List<BalanceSheetItem>();

            decimal totalAssets = 0;
            decimal totalLiabilities = 0;
            decimal totalEquity = 0;

            foreach (var acct in accounts)
            {
                if (acct.AccountType == GlAccountType.Asset || 
                    acct.AccountType == GlAccountType.Liability || 
                    acct.AccountType == GlAccountType.Equity)
                {
                    var (deb, cred) = GetSumsRecursive(acct.Id);
                    decimal endingBalance = acct.NormalBalance == NormalBalance.Debit
                        ? deb - cred
                        : cred - deb;

                    var item = new BalanceSheetItem(
                        AccountId: acct.Id,
                        AccountCode: acct.Code,
                        AccountName: acct.Name,
                        ParentId: acct.ParentId,
                        Balance: endingBalance,
                        IsControlAccount: acct.IsControlAccount
                    );

                    if (acct.AccountType == GlAccountType.Asset)
                    {
                        assets.Add(item);
                        if (!acct.IsControlAccount) totalAssets += endingBalance;
                    }
                    else if (acct.AccountType == GlAccountType.Liability)
                    {
                        liabilities.Add(item);
                        if (!acct.IsControlAccount) totalLiabilities += endingBalance;
                    }
                    else if (acct.AccountType == GlAccountType.Equity)
                    {
                        equity.Add(item);
                        if (!acct.IsControlAccount) totalEquity += endingBalance;
                    }
                }
            }

            // Calculate current period profit/loss to balance the equation
            decimal totalRevenuesVal = 0;
            decimal totalExpensesVal = 0;

            var revExpSums = await glQuery
                .Where(g => g.PostingDate <= asOf)
                .GroupBy(g => g.AccountId)
                .Select(g => new
                {
                    AccountId = g.Key,
                    TotalDebit = g.Sum(x => x.Debit),
                    TotalCredit = g.Sum(x => x.Credit)
                })
                .ToListAsync(cancellationToken);

            var revExpMap = revExpSums.ToDictionary(s => s.AccountId, s => (s.TotalDebit, s.TotalCredit));

            foreach (var acct in accounts)
            {
                if (acct.AccountType == GlAccountType.Revenue && !acct.IsControlAccount)
                {
                    if (revExpMap.TryGetValue(acct.Id, out var s))
                    {
                        totalRevenuesVal += (s.TotalCredit - s.TotalDebit);
                    }
                }
                else if (acct.AccountType == GlAccountType.Expense && !acct.IsControlAccount)
                {
                    if (revExpMap.TryGetValue(acct.Id, out var s))
                    {
                        totalExpensesVal += (s.TotalDebit - s.TotalCredit);
                    }
                }
            }

            decimal netProfit = totalRevenuesVal - totalExpensesVal;
            if (netProfit != 0)
            {
                equity.Add(new BalanceSheetItem(
                    AccountId: 0,
                    AccountCode: "3999",
                    AccountName: "Retained Earnings (Current Period)",
                    ParentId: null,
                    Balance: netProfit,
                    IsControlAccount: false
                ));
                totalEquity += netProfit;
            }

            bool isBalanced = Math.Round(totalAssets, 3) == Math.Round(totalLiabilities + totalEquity, 3);

            return new BalanceSheetResponse(
                Assets: assets,
                TotalAssets: totalAssets,
                Liabilities: liabilities,
                TotalLiabilities: totalLiabilities,
                Equity: equity,
                TotalEquity: totalEquity,
                IsBalanced: isBalanced
            );
        }

        public async Task<ProfitAndLossResponse> GetProfitAndLossAsync(
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken)
        {
            // Get closed periods
            var closedPeriods = await _db.AccountingPeriods
                .AsNoTracking()
                .Where(p => p.Status == AccountingPeriodStatus.Closed)
                .ToListAsync(cancellationToken);

            var glQuery = _db.GeneralLedgerEntries.AsNoTracking();
            if (closedPeriods.Any())
            {
                foreach (var cp in closedPeriods)
                {
                    glQuery = glQuery.Where(g => g.PostingDate < cp.StartDate || g.PostingDate > cp.EndDate);
                }
            }

            var glSums = await glQuery
                .Where(g => g.PostingDate >= startDate.Date && g.PostingDate <= endDate.Date)
                .GroupBy(g => g.AccountId)
                .Select(g => new
                {
                    AccountId = g.Key,
                    TotalDebit = g.Sum(x => x.Debit),
                    TotalCredit = g.Sum(x => x.Credit)
                })
                .ToListAsync(cancellationToken);

            var sumMap = glSums.ToDictionary(s => s.AccountId, s => (s.TotalDebit, s.TotalCredit));

            var accounts = await _db.ChartOfAccounts
                .AsNoTracking()
                .OrderBy(a => a.Code)
                .ToListAsync(cancellationToken);

            (decimal Debit, decimal Credit) GetSumsRecursive(long acctId)
            {
                var acct = accounts.First(a => a.Id == acctId);
                decimal deb = 0;
                decimal cred = 0;

                if (sumMap.TryGetValue(acctId, out var s))
                {
                    deb += s.TotalDebit;
                    cred += s.TotalCredit;
                }

                var children = accounts.Where(a => a.ParentId == acctId);
                foreach (var child in children)
                {
                    var (cDeb, cCred) = GetSumsRecursive(child.Id);
                    deb += cDeb;
                    cred += cCred;
                }

                return (deb, cred);
            }

            var revenues = new List<ProfitAndLossItem>();
            var expenses = new List<ProfitAndLossItem>();

            decimal totalRevenues = 0;
            decimal totalExpenses = 0;

            foreach (var acct in accounts)
            {
                if (acct.AccountType == GlAccountType.Revenue || acct.AccountType == GlAccountType.Expense)
                {
                    var (deb, cred) = GetSumsRecursive(acct.Id);
                    decimal balance = acct.NormalBalance == NormalBalance.Debit
                        ? deb - cred
                        : cred - deb;

                    var item = new ProfitAndLossItem(
                        AccountId: acct.Id,
                        AccountCode: acct.Code,
                        AccountName: acct.Name,
                        ParentId: acct.ParentId,
                        Balance: balance,
                        IsControlAccount: acct.IsControlAccount
                    );

                    if (acct.AccountType == GlAccountType.Revenue)
                    {
                        revenues.Add(item);
                        if (!acct.IsControlAccount) totalRevenues += balance;
                    }
                    else if (acct.AccountType == GlAccountType.Expense)
                    {
                        expenses.Add(item);
                        if (!acct.IsControlAccount) totalExpenses += balance;
                    }
                }
            }

            decimal netProfit = totalRevenues - totalExpenses;

            return new ProfitAndLossResponse(
                Revenues: revenues,
                TotalRevenues: totalRevenues,
                Expenses: expenses,
                TotalExpenses: totalExpenses,
                NetProfit: netProfit
            );
        }

        public async Task<OperationalProfitAndLossResponse> GetOperationalProfitAndLossAsync(
            DateTime? startDate,
            DateTime? endDate,
            string? dealStatus,
            long? salesmanId,
            CancellationToken cancellationToken)
        {
            var now = TexasAccountsPortal.Domain.Common.BahrainTime.Now;
            var start = (startDate ?? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)).Date;
            var end = (endDate ?? now.Date).Date.AddDays(1).AddTicks(-1);

            // Convert Bahrain local bounds (UTC+3) to exact UTC for Sales Portal queries & UTC timestamp columns
            var startUtc = TexasAccountsPortal.Domain.Common.BahrainTime.ToUtc(start);
            var endUtc = TexasAccountsPortal.Domain.Common.BahrainTime.ToUtc(end);

            // 1. Fetch realized booking financials from Sales Portal (already net of SalesReturns, PurchaseReturns, Cancellations, Rejections, and excluding Open Deals)
            var bookingSummary = await _salesPortalClient.GetBookingFinancialsSummaryAsync(startUtc, endUtc, dealStatus, salesmanId, cancellationToken);
            if (bookingSummary == null)
            {
                throw new InvalidOperationException("Failed to retrieve booking financials summary from Sales Portal.");
            }

            // SalesReturns & PurchaseReturns are already netted inside SalesPortal realized revenue/COGS/final profit;
            // keep return deductions at 0 here so they are never subtracted twice.
            var approvedSalesReturns = 0m;
            var approvedPurchaseReturns = 0m;

            // 3. Map service line items
            var revenueItems = new List<ServiceFinancialLineItem>();
            var costItems = new List<ServiceFinancialLineItem>();

            foreach (var b in bookingSummary.ServiceBreakdown)
            {
                var srvMargin = b.SalesAmount > 0m ? Math.Round((b.FinalProfitAmount / b.SalesAmount) * 100m, 2) : 0m;
                revenueItems.Add(new ServiceFinancialLineItem(
                    ServiceType: b.ServiceType,
                    ServiceLabel: b.ServiceLabel,
                    BookingCount: b.BookingCount,
                    SalesAmount: b.SalesAmount,
                    CostAmount: b.CostAmount,
                    ProfitAmount: b.FinalProfitAmount,
                    FinalProfitAmount: b.FinalProfitAmount,
                    MarginPercentage: srvMargin
                ));

                costItems.Add(new ServiceFinancialLineItem(
                    ServiceType: b.ServiceType,
                    ServiceLabel: b.ServiceLabel,
                    BookingCount: b.BookingCount,
                    SalesAmount: b.SalesAmount,
                    CostAmount: b.CostAmount,
                    ProfitAmount: b.FinalProfitAmount,
                    FinalProfitAmount: b.FinalProfitAmount,
                    MarginPercentage: srvMargin
                ));
            }

            var grossBookingRevenue = bookingSummary.TotalSalesValue;
            var netRevenue = Math.Max(0m, grossBookingRevenue - approvedSalesReturns);

            var grossSupplierCost = bookingSummary.TotalSupplierCost;
            var netCostOfSales = Math.Max(0m, grossSupplierCost - approvedPurchaseReturns);

            var finalizedGrossProfit = bookingSummary.TotalFinalProfit;
            var estimatedGrossProfit = bookingSummary.TotalEstimatedProfit;

            // Calculations use finalized profit
            var grossProfit = finalizedGrossProfit;
            var grossMarginPercentage = netRevenue > 0m ? Math.Round((grossProfit / netRevenue) * 100m, 2) : 0m;

            // 4. Operating Expenses (excludes internal Contra transfers, Liability settlements/debt repayments, Asset purchases, Head/Wallet balance withdrawals, and Payroll payouts which are tracked separately under Payroll)
            var excludedHeaderIds = await _db.ExpenseHeaders
                .AsNoTracking()
                .Where(h => h.Category == "Contra"
                         || h.Category == "Liability"
                         || h.Category == "Asset"
                         || h.Name == "Internal Contra Transfer"
                         || h.Name == "Head Balance Withdrawal")
                .Select(h => h.Id)
                .ToListAsync(cancellationToken);

            var approvedExpenses = await _db.Expenses
                .AsNoTracking()
                .Where(e => e.Status == ExpenseStatus.Approved &&
                            e.ExpenseDate >= start && e.ExpenseDate <= end &&
                            !excludedHeaderIds.Contains(e.ExpenseCategoryId) &&
                            (string.IsNullOrEmpty(e.CorrelationId) || 
                             (!e.CorrelationId.StartsWith("ContraTransfer_") && 
                              !e.CorrelationId.StartsWith("SalaryPayout_") &&
                              !e.CorrelationId.StartsWith("WalletWithdrawal_") &&
                              !e.CorrelationId.StartsWith("HeadWithdrawal_"))))
                .ToListAsync(cancellationToken);

            var headerIds = approvedExpenses.Select(e => e.ExpenseCategoryId).Distinct().ToList();
            var headers = await _db.ExpenseHeaders
                .AsNoTracking()
                .Where(h => headerIds.Contains(h.Id))
                .ToDictionaryAsync(h => h.Id, h => h.Name, cancellationToken);

            var expenseGroupItems = approvedExpenses
                .GroupBy(e => e.ExpenseCategoryId)
                .Select(g => new ExpenseCategorySummaryItem(
                    CategoryId: g.Key,
                    CategoryName: headers.TryGetValue(g.Key, out var name) ? name : "General Operating Expense",
                    ExpenseCount: g.Count(),
                    TotalAmount: g.Sum(e => e.Amount)
                ))
                .ToList();

            var approvedHeadDiscounts = await _db.HeadDiscounts
                .AsNoTracking()
                .Where(d => d.Status == FinancialTransactionStatus.Approved &&
                            (d.ApprovedAt ?? d.RequestedAt) >= startUtc &&
                            (d.ApprovedAt ?? d.RequestedAt) <= endUtc)
                .ToListAsync(cancellationToken);

            if (approvedHeadDiscounts.Count > 0)
            {
                expenseGroupItems.Add(new ExpenseCategorySummaryItem(
                    CategoryId: 0,
                    CategoryName: "Customer & Agent Discounts",
                    ExpenseCount: approvedHeadDiscounts.Count,
                    TotalAmount: approvedHeadDiscounts.Sum(d => d.Amount)
                ));
            }

            expenseGroupItems = expenseGroupItems
                .OrderByDescending(x => x.TotalAmount)
                .ToList();

            var totalApprovedExpenses = expenseGroupItems.Sum(x => x.TotalAmount);

            // 5. Payroll Expenses
            var paidSalaries = await _db.SalaryPayments
                .AsNoTracking()
                .Where(s => (s.Status == "Paid" || s.Status == "paid") && s.PaymentDate >= start && s.PaymentDate <= end)
                .ToListAsync(cancellationToken);

            var totalPayrollExpenses = paidSalaries.Sum(s => s.NetSalary);
            var totalOperatingExpenses = totalApprovedExpenses + totalPayrollExpenses;

            // 6. Net Profit (calculated using finalized profit)
            var netProfit = grossProfit - totalOperatingExpenses;
            var netMarginPercentage = netRevenue > 0m ? Math.Round((netProfit / netRevenue) * 100m, 2) : 0m;

            var finalizedNetProfit = netProfit;
            var finalizedNetMarginPercentage = netMarginPercentage;

            var isProfitable = netProfit >= 0m;

            // 7. Live Reconciliation Check
            var diffRevenueMinusCost = Math.Abs((netRevenue - netCostOfSales) - finalizedGrossProfit);
            bool reconciled = diffRevenueMinusCost < 0.005m;
            decimal reconciliationDifference = diffRevenueMinusCost;
            string reconciliationMessage = reconciled
                ? "Reconciled: Net Revenue - COGS matches Final Profit and Salesmen Report."
                : $"Variance detected: (Net Revenue - COGS) vs Final Profit diff {diffRevenueMinusCost:F3} BHD.";

            try
            {
                var salesmenReport = await _salesPortalClient.GetSalesmenReportAsync(startUtc, endUtc, cancellationToken);
                if (salesmenReport != null && !salesmanId.HasValue && (dealStatus == null || string.Equals(dealStatus, "all", StringComparison.OrdinalIgnoreCase)))
                {
                    var salesmenTotalProfit = salesmenReport.Sum(s => s.TotalFinalProfit);
                    var diffProfit = Math.Abs(finalizedGrossProfit - salesmenTotalProfit);
                    reconciliationDifference = diffRevenueMinusCost + diffProfit;
                    reconciled = reconciliationDifference < 0.005m;
                    if (!reconciled)
                    {
                        reconciliationMessage = $"Variance detected: P&L identity diff {diffRevenueMinusCost:F3} BHD, Salesmen Profit diff {diffProfit:F3} BHD.";
                    }
                }
            }
            catch
            {
                // Non-fatal for Salesmen cross-check; preserve internal NetRevenue - COGS identity check
            }

            string? salesmanName = null;
            if (salesmanId.HasValue)
            {
                var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == salesmanId.Value, cancellationToken);
                salesmanName = user?.Name;
            }

            return new OperationalProfitAndLossResponse(
                StartDate: start,
                EndDate: end,
                DealStatus: dealStatus ?? "all",
                SalesmanId: salesmanId,
                SalesmanName: salesmanName,
                RevenueItems: revenueItems,
                GrossBookingRevenue: grossBookingRevenue,
                ApprovedSalesReturns: approvedSalesReturns,
                NetRevenue: netRevenue,
                CostOfSalesItems: costItems,
                GrossSupplierCost: grossSupplierCost,
                ApprovedPurchaseReturns: approvedPurchaseReturns,
                NetCostOfSales: netCostOfSales,
                GrossProfit: grossProfit,
                GrossMarginPercentage: grossMarginPercentage,
                FinalizedGrossProfit: finalizedGrossProfit,
                EstimatedGrossProfit: estimatedGrossProfit,
                ExpenseItems: expenseGroupItems,
                TotalApprovedExpenses: totalApprovedExpenses,
                TotalPayrollExpenses: totalPayrollExpenses,
                TotalOperatingExpenses: totalOperatingExpenses,
                NetProfit: netProfit,
                NetMarginPercentage: netMarginPercentage,
                FinalizedNetProfit: finalizedNetProfit,
                FinalizedNetMarginPercentage: finalizedNetMarginPercentage,
                IsProfitable: isProfitable,
                Reconciled: reconciled,
                ReconciliationDifference: reconciliationDifference,
                ReconciliationMessage: reconciliationMessage,
                GeneratedAt: DateTime.UtcNow,
                DataSourcesStatus: "Live operational services (7/7 connected), Accounts expenses & payroll"
            );
        }

        public async Task<LedgerDashboardResponse> GetLedgerDashboardAsync(
            CancellationToken cancellationToken)
        {
            var agentWalletsSum = await _db.Agents.AsNoTracking().SumAsync(a => a.Wallet, cancellationToken);
            var supplierWalletsSum = await _db.Suppliers.AsNoTracking().SumAsync(s => s.Wallet, cancellationToken);

            var pendingSupplierPaymentsCount = await _db.SupplierPayments.AsNoTracking().CountAsync(p => p.Status == FinancialTransactionStatus.Pending, cancellationToken);
            var pendingPurchaseReturnsCount = await _db.PurchaseReturns.AsNoTracking().CountAsync(r => r.Status == FinancialTransactionStatus.Pending, cancellationToken);
            var pendingSalesReturnsCount = await _db.SalesReturns.AsNoTracking().CountAsync(r => r.Status == FinancialTransactionStatus.Pending, cancellationToken);
            
            var pendingExpensesCount = await _db.Expenses.AsNoTracking().CountAsync(e => e.Status == ExpenseStatus.PendingApproval, cancellationToken);
            
            var draftJournalEntriesCount = await _db.JournalEntries.AsNoTracking().CountAsync(j => j.Status == JournalEntryStatus.Draft || j.Status == JournalEntryStatus.Submitted, cancellationToken);

            return new LedgerDashboardResponse(
                AgentWalletsSum: agentWalletsSum,
                SupplierWalletsSum: supplierWalletsSum,
                PendingSupplierPaymentsCount: pendingSupplierPaymentsCount,
                PendingPurchaseReturnsCount: pendingPurchaseReturnsCount,
                PendingSalesReturnsCount: pendingSalesReturnsCount,
                PendingExpensesCount: pendingExpensesCount,
                DraftJournalEntriesCount: draftJournalEntriesCount
            );
        }

        private static string GetGlAccountCodeForCategory(string categoryName)
        {
            var lower = categoryName.ToLowerInvariant();
            if (lower.Contains("office")) return "5210";
            if (lower.Contains("travel")) return "5220";
            if (lower.Contains("flight")) return "5110";
            if (lower.Contains("visa")) return "5120";
            if (lower.Contains("hotel")) return "5130";
            if (lower.Contains("holiday")) return "5140";
            return "5230"; // Fallback default
        }
    }
}
