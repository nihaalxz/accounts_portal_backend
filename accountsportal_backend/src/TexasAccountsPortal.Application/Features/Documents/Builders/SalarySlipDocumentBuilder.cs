using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TexasAccountsPortal.Application.Features.Documents.Models;
using TexasAccountsPortal.Application.Features.Documents.Services;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Domain.Common;

namespace TexasAccountsPortal.Application.Features.Documents.Builders;

public class SalarySlipDocumentBuilder : IDocumentBuilder
{
    private readonly IPayrollService _payrollService;
    private readonly IAccountsDbContext _dbContext;
    private readonly DocumentOptions _options;

    private static readonly HashSet<string> SupportedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "salary-slip", "salaryslip", "payslip", "salary-voucher", "payroll-slip"
    };

    public SalarySlipDocumentBuilder(
        IPayrollService payrollService,
        IAccountsDbContext dbContext,
        IOptions<DocumentOptions> options)
    {
        _payrollService = payrollService;
        _dbContext = dbContext;
        _options = options.Value ?? new DocumentOptions();
    }

    private static string NormalizeType(string type)
    {
        if (string.IsNullOrWhiteSpace(type)) return string.Empty;
        var key = type.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");
        if (key is "salaryslip" or "payslip" or "salaryvoucher" or "payrollslip") return "salary-slip";
        return key;
    }

    public bool CanBuild(string category, string type)
    {
        var norm = NormalizeType(type);
        if (!SupportedTypes.Contains(norm)) return false;

        var cat = (category ?? string.Empty).Trim().ToLowerInvariant();
        return cat is "receipt" or "voucher" or "report" or "invoice";
    }

    public async Task<DocumentDataModel?> BuildAsync(DocumentBuildArgs args, CancellationToken ct = default)
    {
        long paymentId = args.EntityId ?? 0;
        if (paymentId <= 0 && args.QueryParams.TryGetValue("id", out var idStr) && long.TryParse(idStr, out var parsedId))
        {
            paymentId = parsedId;
        }
        if (paymentId <= 0 && args.QueryParams.TryGetValue("paymentId", out var pidStr) && long.TryParse(pidStr, out var parsedPid))
        {
            paymentId = parsedPid;
        }
        if (paymentId <= 0) return null;

        var payment = await _payrollService.GetSalaryPaymentByIdAsync(paymentId, ct);
        if (payment == null) return null;

        string paidFrom = string.Equals(payment.PaymentMethod, "Cash Account", StringComparison.OrdinalIgnoreCase)
            ? (payment.CashAccountName ?? "Cash Account")
            : (payment.BankAccountName ?? "Bank Account");
        string fullChannel = $"{payment.PaymentMethod} ({paidFrom})";

        string preparedBy = "Master Accountant";
        if (payment.PaidByUserId > 0)
        {
            var user = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == payment.PaidByUserId, ct);
            if (user != null && !string.IsNullOrWhiteSpace(user.Name)) preparedBy = user.Name;
        }

        string monthName = payment.PayrollMonth >= 1 && payment.PayrollMonth <= 12
            ? CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(payment.PayrollMonth)
            : payment.PayrollMonth.ToString();

        string payoutTypeLabel = payment.PayoutType switch
        {
            "Advance" => "Salary Advance",
            "ExtraIncentive" => "Extra Incentive (Direct)",
            _ => "Salary Payout"
        };

        string docNo = !string.IsNullOrWhiteSpace(payment.TransactionReference)
            ? payment.TransactionReference
            : $"PAY-{payment.Id}";

        var rows = new List<List<string>>();
        int sno = 1;

        if (payment.BasicSalary > 0)
        {
            var baseLabel = payment.PayoutType == "Advance"
                ? $"Salary Advance Disbursement ({monthName} {payment.PayrollYear})"
                : $"Basic Salary / Wallet Payout ({monthName} {payment.PayrollYear})";
            rows.Add(new List<string> { sno++.ToString(), baseLabel, "Earning / Payout", payment.BasicSalary.ToString("0.000") });
        }
        if (payment.Incentive > 0)
        {
            rows.Add(new List<string> { sno++.ToString(), $"Incentive ({monthName} {payment.PayrollYear})", "Earning", payment.Incentive.ToString("0.000") });
        }
        if (payment.Bonus > 0)
        {
            rows.Add(new List<string> { sno++.ToString(), $"Bonus ({monthName} {payment.PayrollYear})", "Earning", payment.Bonus.ToString("0.000") });
        }
        if (payment.Allowance > 0)
        {
            rows.Add(new List<string> { sno++.ToString(), $"Allowance ({monthName} {payment.PayrollYear})", "Earning", payment.Allowance.ToString("0.000") });
        }
        if (payment.Deduction > 0)
        {
            rows.Add(new List<string> { sno++.ToString(), $"Salary Deduction ({monthName} {payment.PayrollYear})", "Deduction", $"-{payment.Deduction:0.000}" });
        }

        if (rows.Count == 0)
        {
            rows.Add(new List<string> { "1", $"{payoutTypeLabel} ({monthName} {payment.PayrollYear})", "Payout", payment.NetSalary.ToString("0.000") });
        }

        decimal grossEarnings = payment.BasicSalary + payment.Incentive + payment.Bonus + payment.Allowance;

        return new DocumentDataModel
        {
            Category = "Receipt",
            Title = "OFFICIAL PAYSLIP VOUCHER",
            Subtitle = $"{payoutTypeLabel} — {monthName} {payment.PayrollYear}",
            DocumentNo = docNo,
            Date = BahrainTime.ToBahrainTime(payment.PaymentDate),
            CustomerName = payment.EmployeeName,
            ClientType = $"{payment.PortalType} Staff",
            RemarksNote = string.IsNullOrWhiteSpace(payment.Remarks)
                ? $"{payoutTypeLabel} disbursed via {fullChannel}."
                : payment.Remarks,
            PreparedBy = preparedBy,
            AccountantName = "Master Accountant",
            AmountInWords = NumberToWordsConverter.ToBhdWords(payment.NetSalary),
            Options = _options,
            MetaData = new List<KeyValuePair<string, string>>
            {
                new("Voucher No", docNo),
                new("Employee Name", payment.EmployeeName),
                new("Employee Code", payment.EmployeeCode),
                new("Department / Portal", $"{payment.PortalType} Staff"),
                new("Pay Period", $"{monthName} {payment.PayrollYear}"),
                new("Payout Type", payoutTypeLabel),
                new("Payment Channel", fullChannel),
                new("Payment Date", BahrainTime.ToBahrainTime(payment.PaymentDate).ToString("dd/MM/yyyy")),
                new("Status", payment.Status.ToUpperInvariant())
            },
            Table = new DocumentTable
            {
                Columns = new List<DocumentColumn>
                {
                    new() { Header = "S NO.", RelativeWidth = 0.7f, Alignment = ColumnAlignment.Center },
                    new() { Header = "PAY COMPONENT / DESCRIPTION", RelativeWidth = 4.5f, Alignment = ColumnAlignment.Left },
                    new() { Header = "CATEGORY", RelativeWidth = 1.8f, Alignment = ColumnAlignment.Center },
                    new() { Header = "AMOUNT (BHD)", RelativeWidth = 1.6f, Alignment = ColumnAlignment.Right, IsBold = true, IsMonoFont = true }
                },
                Rows = rows
            },
            Totals = new DocumentTotals
            {
                SubTotal = grossEarnings,
                NetTotal = payment.NetSalary,
                NetTotalLabel = "Net Salary Paid",
                Currency = "BHD"
            }
        };
    }
}
