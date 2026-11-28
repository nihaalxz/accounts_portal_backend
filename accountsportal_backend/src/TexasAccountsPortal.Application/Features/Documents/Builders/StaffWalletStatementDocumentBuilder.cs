using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TexasAccountsPortal.Application.Features.Documents.Models;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Domain.Common;

namespace TexasAccountsPortal.Application.Features.Documents.Builders;

public class StaffWalletStatementDocumentBuilder : IDocumentBuilder
{
    private readonly IPayrollService _payrollService;
    private readonly DocumentOptions _options;

    private static readonly HashSet<string> SupportedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "staff-wallet-statement",
        "staff-wallet",
        "salary-wallet-statement",
        "payroll-wallet-statement"
    };

    public StaffWalletStatementDocumentBuilder(
        IPayrollService payrollService,
        IOptions<DocumentOptions> options)
    {
        _payrollService = payrollService;
        _options = options.Value ?? new DocumentOptions();
    }

    private static string NormalizeType(string type)
    {
        if (string.IsNullOrWhiteSpace(type)) return string.Empty;
        var key = type.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");
        if (key is "staffwalletstatement" or "staffwallet" or "salarywalletstatement" or "payrollwalletstatement")
        {
            return "staff-wallet-statement";
        }
        return key;
    }

    public bool CanBuild(string category, string type)
    {
        return string.Equals(category, "report", StringComparison.OrdinalIgnoreCase)
            && SupportedTypes.Contains(NormalizeType(type));
    }

    public async Task<DocumentDataModel?> BuildAsync(DocumentBuildArgs args, CancellationToken ct = default)
    {
        var q = args.QueryParams;

        long profileId = args.EntityId ?? 0;
        if (profileId <= 0 && q.TryGetValue("profileId", out var pidStr) && long.TryParse(pidStr, out var parsedPid))
        {
            profileId = parsedPid;
        }
        if (profileId <= 0 && q.TryGetValue("id", out var idStr) && long.TryParse(idStr, out var parsedId))
        {
            profileId = parsedId;
        }
        if (profileId <= 0)
        {
            return null;
        }

        string? txTypeFilter = q.TryGetValue("type", out var tVal) && !string.IsNullOrWhiteSpace(tVal) && !string.Equals(tVal, "all", StringComparison.OrdinalIgnoreCase)
            ? tVal.Trim()
            : null;
        DateTime? start = q.TryGetValue("startDate", out var sStr) && DateTime.TryParse(sStr, out var sDt) ? sDt.Date : null;
        DateTime? end = q.TryGetValue("endDate", out var eStr) && DateTime.TryParse(eStr, out var eDt) ? eDt.Date : null;
        string? search = q.TryGetValue("search", out var qStr) && !string.IsNullOrWhiteSpace(qStr) ? qStr.Trim() : null;

        var statement = await _payrollService.GetStaffWalletStatementAsync(profileId, ct: ct);
        if (statement == null)
        {
            return null;
        }

        var profile = statement.Profile;
        var currency = string.IsNullOrWhiteSpace(profile.Currency) ? "BHD" : profile.Currency;

        var orderedAll = statement.Transactions
            .OrderBy(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .ToList();

        decimal openingBalance = 0m;
        if (start.HasValue)
        {
            var priorTx = orderedAll.LastOrDefault(t => t.CreatedAt.Date < start.Value);
            openingBalance = priorTx?.BalanceAfter ?? 0m;
        }
        else if (orderedAll.Any())
        {
            openingBalance = orderedAll[0].BalanceBefore;
        }

        var filtered = orderedAll.AsEnumerable();
        if (start.HasValue)
        {
            filtered = filtered.Where(t => t.CreatedAt.Date >= start.Value);
        }
        if (end.HasValue)
        {
            filtered = filtered.Where(t => t.CreatedAt.Date <= end.Value);
        }
        if (!string.IsNullOrWhiteSpace(txTypeFilter))
        {
            filtered = filtered.Where(t => string.Equals(t.TransactionType, txTypeFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            filtered = filtered.Where(t =>
                (t.Description?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (t.Remarks?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (t.TransactionType?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (t.SalaryPaymentId.HasValue && $"PAY-{t.SalaryPaymentId.Value}".Contains(search, StringComparison.OrdinalIgnoreCase)) ||
                (t.FinancialTransactionId.HasValue && $"TXN-{t.FinancialTransactionId.Value}".Contains(search, StringComparison.OrdinalIgnoreCase)));
        }

        var periodTxs = filtered.ToList();

        var model = new DocumentDataModel
        {
            Category = "Report",
            Title = "SALARY STATEMENT",
            Subtitle = "Staff Salary & Running Balance Statement",
            DocumentNo = $"WAL-{profile.SalaryProfileId}",
            CustomerName = profile.EmployeeName,
            ClientType = string.IsNullOrWhiteSpace(profile.Designation) ? null : profile.Designation,
            CustomerContact = string.IsNullOrWhiteSpace(profile.EmployeeEmail) ? null : profile.EmployeeEmail,
            PreparedBy = "Texas Accounts Portal",
            Date = BahrainTime.Now,
            Options = _options
        };

        if (start.HasValue) model.ActiveFilters.Add(new KeyValuePair<string, string>("From Date", start.Value.ToString("dd/MM/yyyy")));
        if (end.HasValue) model.ActiveFilters.Add(new KeyValuePair<string, string>("To Date", end.Value.ToString("dd/MM/yyyy")));
        if (!string.IsNullOrWhiteSpace(txTypeFilter)) model.ActiveFilters.Add(new KeyValuePair<string, string>("Type", txTypeFilter));
        if (!string.IsNullOrWhiteSpace(search)) model.ActiveFilters.Add(new KeyValuePair<string, string>("Search", search));

        decimal totalOwedAdded = 0m;
        decimal totalPaidOrDeducted = 0m;

        model.Table.Columns = new List<DocumentColumn>
        {
            new() { Header = "DATE", RelativeWidth = 1.3f, Alignment = ColumnAlignment.Left },
            new() { Header = "TYPE", RelativeWidth = 1.4f, IsBold = true },
            new() { Header = "PERIOD", RelativeWidth = 0.9f, Alignment = ColumnAlignment.Center },
            new() { Header = "DESCRIPTION / REMARKS", RelativeWidth = 2.6f },
            new() { Header = $"OWED (-) ({currency})", RelativeWidth = 1.1f, Alignment = ColumnAlignment.Right },
            new() { Header = $"PAID / DED (+) ({currency})", RelativeWidth = 1.2f, Alignment = ColumnAlignment.Right },
            new() { Header = $"BALANCE ({currency})", RelativeWidth = 1.2f, Alignment = ColumnAlignment.Right, IsMonoFont = true, IsBold = true }
        };

        foreach (var tx in periodTxs)
        {
            decimal owedAmt = tx.Amount < 0m ? Math.Abs(tx.Amount) : 0m;
            decimal paidAmt = tx.Amount > 0m ? tx.Amount : 0m;
            totalOwedAdded += owedAmt;
            totalPaidOrDeducted += paidAmt;

            string periodText = tx.PayrollMonth.HasValue && tx.PayrollYear.HasValue
                ? $"{tx.PayrollMonth.Value:D2}/{tx.PayrollYear.Value}"
                : "-";

            string desc = string.IsNullOrWhiteSpace(tx.Remarks)
                ? tx.Description
                : $"{tx.Description} — {tx.Remarks}";

            string balFormatted = tx.BalanceAfter > 0m
                ? $"+{tx.BalanceAfter:0.000}"
                : $"{tx.BalanceAfter:0.000}";

            model.Table.Rows.Add(new List<string>
            {
                tx.CreatedAt.AddHours(3).ToString("dd/MM/yyyy HH:mm"),
                tx.TransactionType,
                periodText,
                desc,
                owedAmt > 0m ? owedAmt.ToString("0.000") : "-",
                paidAmt > 0m ? paidAmt.ToString("0.000") : "-",
                balFormatted
            });
        }

        string currentWalletDisplay = profile.Wallet > 0m
            ? $"+{profile.Wallet:0.000} {currency}"
            : $"{profile.Wallet:0.000} {currency}";

        model.Table.TotalRow = new List<string>
        {
            "TOTALS",
            $"{periodTxs.Count} Entries",
            "-",
            "Net Period Movement",
            totalOwedAdded.ToString("0.000"),
            totalPaidOrDeducted.ToString("0.000"),
            profile.Wallet > 0m ? $"+{profile.Wallet:0.000}" : $"{profile.Wallet:0.000}"
        };

        string walletStanding = profile.Wallet < 0m
            ? "Owed to Staff (-)"
            : profile.Wallet > 0m
                ? "Advance Paid (+)"
                : "Settled";
        string highlightColor = profile.Wallet < 0m
            ? "#dc2626"
            : profile.Wallet > 0m
                ? "#059669"
                : "#64748b";

        model.SummaryCards.Add(new DocumentSummaryCard
        {
            Label = "Opening Balance",
            Value = openingBalance > 0m ? $"+{openingBalance:0.000} {currency}" : $"{openingBalance:0.000} {currency}",
            Subtext = "Brought forward",
            HighlightColor = "#64748b"
        });
        model.SummaryCards.Add(new DocumentSummaryCard
        {
            Label = "Accrued / Owed (-)",
            Value = $"{totalOwedAdded:0.000} {currency}",
            Subtext = "Salaries & extra incentives owed",
            HighlightColor = "#dc2626"
        });
        model.SummaryCards.Add(new DocumentSummaryCard
        {
            Label = "Paid / Deducted (+)",
            Value = $"{totalPaidOrDeducted:0.000} {currency}",
            Subtext = "Payouts, advances & deductions",
            HighlightColor = "#059669"
        });
        model.SummaryCards.Add(new DocumentSummaryCard
        {
            Label = "Current Wallet Balance",
            Value = currentWalletDisplay,
            Subtext = walletStanding,
            HighlightColor = highlightColor
        });

        model.MetaData.Add(new KeyValuePair<string, string>("Staff Name", profile.EmployeeName));
        if (!string.IsNullOrWhiteSpace(profile.Designation))
        {
            model.MetaData.Add(new KeyValuePair<string, string>("Designation", profile.Designation));
        }
        model.MetaData.Add(new KeyValuePair<string, string>("Basic Salary", $"{profile.BasicSalary:0.000} {currency}"));
        model.MetaData.Add(new KeyValuePair<string, string>("Monthly Incentive", $"{profile.DefaultMonthlyIncentive:0.000} {currency}"));
        model.MetaData.Add(new KeyValuePair<string, string>("Standing", walletStanding));

        model.Totals = new DocumentTotals
        {
            NetTotal = profile.Wallet,
            NetTotalLabel = "Current Wallet Balance",
            Currency = currency
        };

        model.RemarksNote = $"Statement period: {(start.HasValue ? start.Value.ToString("dd/MM/yyyy") : "Inception")} to {(end.HasValue ? end.Value.ToString("dd/MM/yyyy") : "Present")}. Negative (-) indicates salary owed by company; Positive (+) indicates advance paid.";

        return model;
    }
}
