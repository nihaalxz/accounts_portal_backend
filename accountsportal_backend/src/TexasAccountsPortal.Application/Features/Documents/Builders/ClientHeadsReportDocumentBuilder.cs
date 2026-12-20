using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TexasAccountsPortal.Application.Features.Documents.Models;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.SalesEntries;
using TexasAccountsPortal.Domain.Common;

namespace TexasAccountsPortal.Application.Features.Documents.Builders;

/// <summary>
/// Builds PDF directory & wallet balance reports for Client & Agent Heads (/sales/heads).
/// </summary>
public class ClientHeadsReportDocumentBuilder : IDocumentBuilder
{
    private readonly ISalesEntriesService _salesEntriesService;
    private readonly DocumentOptions _options;

    private static readonly HashSet<string> SupportedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "client-heads", "clientheads", "heads", "sales-heads", "salesheads"
    };

    public ClientHeadsReportDocumentBuilder(
        ISalesEntriesService salesEntriesService,
        IOptions<DocumentOptions> options)
    {
        _salesEntriesService = salesEntriesService;
        _options = options.Value ?? new DocumentOptions();
    }

    private static string NormalizeType(string type)
    {
        if (string.IsNullOrWhiteSpace(type)) return string.Empty;
        return type.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "");
    }

    public bool CanBuild(string category, string type)
    {
        var norm = NormalizeType(type);
        return string.Equals(category, "report", StringComparison.OrdinalIgnoreCase)
               && (SupportedTypes.Contains(type) || SupportedTypes.Contains(norm));
    }

    public async Task<DocumentDataModel?> BuildAsync(DocumentBuildArgs args, CancellationToken ct = default)
    {
        var q = args.QueryParams;

        string? search = q.TryGetValue("search", out var sVal) && !string.IsNullOrWhiteSpace(sVal) ? sVal.Trim() : null;
        string? type = q.TryGetValue("type", out var tVal) && !string.IsNullOrWhiteSpace(tVal) && !string.Equals(tVal, "all", StringComparison.OrdinalIgnoreCase) ? tVal.Trim().ToLowerInvariant() : null;
        long? salesmanId = q.TryGetValue("salesmanId", out var smVal) && long.TryParse(smVal, out var parsedSmId) && parsedSmId > 0 ? parsedSmId : null;
        string? sortBy = q.TryGetValue("sortBy", out var sbVal) && !string.IsNullOrWhiteSpace(sbVal) ? sbVal.Trim() : "createdAt";
        string? sortOrder = q.TryGetValue("sortOrder", out var soVal) && !string.IsNullOrWhiteSpace(soVal) ? soVal.Trim() : "desc";
        string balanceFilter = q.TryGetValue("balanceFilter", out var bfVal) && !string.IsNullOrWhiteSpace(bfVal) ? bfVal.Trim().ToLowerInvariant() : "all";
        DateTime? startDate = q.TryGetValue("startDate", out var sdVal) && DateTime.TryParse(sdVal, out var parsedStart) ? parsedStart.Date : null;
        DateTime? endDate = q.TryGetValue("endDate", out var edVal) && DateTime.TryParse(edVal, out var parsedEnd) ? parsedEnd.Date : null;

        // Fetch all matching pages from Sales Portal
        const int batchSize = 1000;
        int currentPage = 1;
        var allHeads = new List<HeadSummaryResponse>();
        var seenIds = new HashSet<long>();

        while (true)
        {
            var pageResult = await _salesEntriesService.GetHeadsAsync(
                currentPage,
                batchSize,
                search,
                type,
                salesmanId,
                sortBy,
                sortOrder,
                balanceFilter,
                startDate,
                endDate,
                ct);

            var batch = pageResult?.Items ?? new List<HeadSummaryResponse>();
            foreach (var h in batch)
            {
                if (seenIds.Add(h.Id))
                {
                    allHeads.Add(h);
                }
            }

            if (batch.Count < batchSize || (pageResult != null && pageResult.TotalCount > 0 && allHeads.Count >= pageResult.TotalCount))
            {
                break;
            }
            currentPage++;
        }

        // Enforce client-side balance guard as well in case fallback cache returns unfiltered items
        if (balanceFilter == "positive")
            allHeads = allHeads.Where(h => h.Wallet > 0m).ToList();
        else if (balanceFilter == "negative")
            allHeads = allHeads.Where(h => h.Wallet < 0m).ToList();
        else if (balanceFilter is "nonzero" or "non-zero" or "exclude-zero" or "excludezero")
            allHeads = allHeads.Where(h => h.Wallet != 0m).ToList();
        else if (balanceFilter == "zero")
            allHeads = allHeads.Where(h => h.Wallet == 0m).ToList();

        string balanceSubtitle = balanceFilter switch
        {
            "positive" => "Filtered View: Positive Wallet Balances Only (Credit Held > 0.000 BHD)",
            "negative" => "Filtered View: Negative Wallet Balances Only (Receivable Debit < 0.000 BHD)",
            "nonzero" or "non-zero" or "exclude-zero" or "excludezero" => "Filtered View: Positive & Negative Balances Only (Excluding Zero)",
            "zero" => "Filtered View: Zero Balance Parties Only (0.000 BHD)",
            _ => "All Registered Customer & Agency Partner Balances"
        };

        string dateSuffix = (startDate.HasValue || endDate.HasValue)
            ? $" ({(startDate.HasValue ? startDate.Value.ToString("dd MMM yyyy") : "Start")} - {(endDate.HasValue ? endDate.Value.ToString("dd MMM yyyy") : "End")})"
            : string.Empty;

        var model = new DocumentDataModel
        {
            Category = "Report",
            Title = "HEADS REPORT",
            Subtitle = balanceSubtitle + dateSuffix,
            PreparedBy = "Texas Accounts Portal",
            Date = BahrainTime.Now,
            Options = _options
        };

        if (salesmanId.HasValue)
        {
            var salesmanName = allHeads.FirstOrDefault(h => !string.IsNullOrWhiteSpace(h.SalesmanName))?.SalesmanName;
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Salesman", salesmanName ?? $"Salesman #{salesmanId.Value}"));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            model.ActiveFilters.Add(new KeyValuePair<string, string>("Search", search));
        }

        decimal totalPositive = allHeads.Where(h => h.Wallet > 0m).Sum(h => h.Wallet);
        decimal totalNegative = allHeads.Where(h => h.Wallet < 0m).Sum(h => h.Wallet);
        decimal netWallet = allHeads.Sum(h => h.Wallet);

        model.SummaryCards.Add(new DocumentSummaryCard
        {
            Label = "Total Positive Balance",
            Value = $"{totalPositive:0.000} BHD",
            HighlightColor = "#059669"
        });
        model.SummaryCards.Add(new DocumentSummaryCard
        {
            Label = "Total Negative Balance",
            Value = $"{totalNegative:0.000} BHD",
            HighlightColor = "#e11d48"
        });
        model.SummaryCards.Add(new DocumentSummaryCard
        {
            Label = "Net Wallet Standing",
            Value = $"{netWallet:0.000} BHD",
            HighlightColor = netWallet >= 0m ? "#0f766e" : "#dc2626"
        });

        model.Table.Columns = new List<DocumentColumn>
        {
            new() { Header = "HEAD", RelativeWidth = 2.3f, IsBold = true },
            new() { Header = "CONTACT", RelativeWidth = 1.7f },
            new() { Header = "SALESMAN", RelativeWidth = 1.5f },
            new() { Header = "WALLET (BHD)", RelativeWidth = 1.3f, Alignment = ColumnAlignment.Right, IsBold = true, IsMonoFont = true },
            new() { Header = "CREATED", RelativeWidth = 1.0f, Alignment = ColumnAlignment.Center, IsMonoFont = true }
        };

        foreach (var h in allHeads)
        {
            string fullName = $"{h.FirstName} {h.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(fullName)) fullName = $"Head #{h.Id}";

            string contact = !string.IsNullOrWhiteSpace(h.MobileNo) ? h.MobileNo : (!string.IsNullOrWhiteSpace(h.Email) ? h.Email : "—");
            string salesman = !string.IsNullOrWhiteSpace(h.SalesmanName) ? h.SalesmanName : "Direct";
            string createdStr = h.CreatedAt != default ? BahrainTime.ToBahrainTime(h.CreatedAt).ToString("dd/MM/yyyy") : "—";

            model.Table.Rows.Add(new List<string>
            {
                fullName,
                contact,
                salesman,
                h.Wallet.ToString("0.000"),
                createdStr
            });
        }

        if (allHeads.Count == 0)
        {
            model.Table.Rows.Add(new List<string>
            {
                "No client heads matching the selected filters", "—", "—", "0.000", "—"
            });
        }

        model.Table.TotalRow = new List<string>
        {
            "TOTAL",
            $"{allHeads.Count} Head(s)",
            "",
            $"{netWallet:0.000} BHD",
            ""
        };

        return model;
    }
}
