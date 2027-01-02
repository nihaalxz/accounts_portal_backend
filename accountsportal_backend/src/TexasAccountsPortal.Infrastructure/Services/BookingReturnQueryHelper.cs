using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed record BookingSupplierPaymentSummaryDto(
        string ServiceType,
        string ExternalReference,
        decimal ApprovedTotal,
        List<ApprovedSupplierPaymentItemDto> Payments
    );

    public sealed record ApprovedSupplierPaymentItemDto(
        long Id,
        decimal Amount,
        string? Reference,
        string? Description,
        string Status,
        DateTime? ApprovedAt
    );

    public sealed record BookingReturnCheckDto(
        bool HasSalesReturn,
        decimal? SalesReturnAmount,
        bool HasPurchaseReturn,
        decimal? PurchaseReturnAmount
    );

    public static class BookingReturnQueryHelper
    {
        public static async Task<HashSet<string>> ResolveRefSetAsync(
            ISalesPortalClient salesPortalClient,
            string? serviceType,
            string externalReference,
            CancellationToken ct = default)
        {
            var set = TransactionReferenceTypeParser.BuildBookingCandidateRefs(serviceType, externalReference);

            void AddVariants(string? rawRef)
            {
                if (string.IsNullOrWhiteSpace(rawRef)) return;
                var trimmed = rawRef.Trim();
                set.Add(trimmed);
                foreach (var variant in TransactionReferenceTypeParser.BuildBookingCandidateRefs(serviceType, trimmed))
                {
                    set.Add(variant);
                }
            }

            try
            {
                var (resolvedId, resolvedDocNo) = await salesPortalClient.ResolveBookingRefAsync(serviceType, externalReference, ct);
                AddVariants(resolvedId);
                AddVariants(resolvedDocNo);
            }
            catch { }

            try
            {
                var docDict = await salesPortalClient.GetBatchDocumentNumbersAsync(
                    new List<(string, string)> { (serviceType ?? string.Empty, externalReference) }, ct);
                if (docDict != null)
                {
                    foreach (var kvp in docDict)
                    {
                        AddVariants(kvp.Value);
                    }
                }
            }
            catch { }

            return set;
        }

        private static bool MatchesServiceType(string? recordServiceType, string? requestedType, TransactionReferenceType? parsedRefType)
        {
            if (!parsedRefType.HasValue || string.IsNullOrWhiteSpace(recordServiceType))
                return true;

            return string.Equals(recordServiceType, requestedType, StringComparison.OrdinalIgnoreCase)
                || TransactionReferenceTypeParser.Normalize(recordServiceType) == parsedRefType.Value;
        }

        public static async Task<BookingSupplierPaymentSummaryDto> GetBookingSupplierPaymentsSummaryAsync(
            IAccountsDbContext dbContext,
            ISalesPortalClient salesPortalClient,
            string? serviceType,
            string externalReference,
            CancellationToken ct = default)
        {
            var sType = serviceType?.Trim() ?? string.Empty;
            var parsedRefType = TransactionReferenceTypeParser.Normalize(sType);
            var refList = (await ResolveRefSetAsync(salesPortalClient, sType, externalReference, ct)).ToList();

            var filteredPayments = await dbContext.SupplierPayments
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                            ((p.ExternalReference != null && refList.Contains(p.ExternalReference)) ||
                             (p.ReferenceNumber != null && refList.Contains(p.ReferenceNumber))))
                .OrderBy(p => p.ApprovedAt ?? p.CreatedAt)
                .ToListAsync(ct);

            filteredPayments = filteredPayments
                .Where(p => MatchesServiceType(p.ServiceType, sType, parsedRefType))
                .ToList();

            var filteredPRs = await dbContext.PurchaseReturns
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                            ((p.OriginalPurchaseReference != null && refList.Contains(p.OriginalPurchaseReference)) ||
                             (p.ExternalReference != null && refList.Contains(p.ExternalReference))))
                .ToListAsync(ct);

            filteredPRs = filteredPRs
                .Where(p => MatchesServiceType(p.ServiceType, sType, parsedRefType))
                .ToList();

            var paymentsSum = filteredPayments.Sum(p => p.Amount);
            var prSum = filteredPRs.Sum(p => p.Amount);
            var netApprovedTotal = Math.Max(0m, paymentsSum - prSum);

            var approvedPayments = filteredPayments.Select(p => new ApprovedSupplierPaymentItemDto(
                p.Id,
                p.Amount,
                p.ReferenceNumber,
                p.Description,
                "Approved",
                p.ApprovedAt
            )).ToList();

            return new BookingSupplierPaymentSummaryDto(
                sType,
                externalReference,
                netApprovedTotal,
                approvedPayments
            );
        }

        public static async Task<BookingReturnCheckDto> CheckReturnsAsync(
            IAccountsDbContext dbContext,
            ISalesPortalClient salesPortalClient,
            string? serviceType,
            string serviceId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(serviceId))
                return new BookingReturnCheckDto(false, null, false, null);

            var sId = serviceId.Trim();
            var st = (serviceType ?? string.Empty).Trim().ToLowerInvariant();
            var parsedRefType = TransactionReferenceTypeParser.Normalize(st);
            var refList = (await ResolveRefSetAsync(salesPortalClient, st, sId, ct)).ToList();

            bool hasSalesReturn = false;
            decimal? salesReturnAmount = null;

            var salesReturnList = (await dbContext.SalesReturns
                .AsNoTracking()
                .Where(r => r.Status == FinancialTransactionStatus.Approved &&
                            ((r.OriginalSaleReference != null && refList.Contains(r.OriginalSaleReference)) ||
                             (r.ExternalReference != null && refList.Contains(r.ExternalReference))))
                .ToListAsync(ct))
                .Where(r => MatchesServiceType(r.ServiceType, st, parsedRefType))
                .ToList();

            if (salesReturnList.Count > 0)
            {
                hasSalesReturn = true;
                salesReturnAmount = salesReturnList.Sum(r => r.Amount);
            }
            else
            {
                var txReturnList = (await dbContext.Transactions
                    .AsNoTracking()
                    .Where(t => t.TransactionType == FinancialTransactionType.SalesReturn &&
                                t.Status == FinancialTransactionStatus.Approved &&
                                (t.ReferenceId == sId || (t.ReferenceId != null && refList.Contains(t.ReferenceId))))
                    .ToListAsync(ct))
                    .Where(t => !parsedRefType.HasValue || !t.ReferenceType.HasValue || t.ReferenceType.Value == parsedRefType.Value)
                    .ToList();

                if (txReturnList.Count > 0)
                {
                    hasSalesReturn = true;
                    salesReturnAmount = txReturnList.Sum(t => t.Amount);
                }
            }

            bool hasPurchaseReturn = false;
            decimal? purchaseReturnAmount = null;

            var prList = (await dbContext.PurchaseReturns
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                            ((p.OriginalPurchaseReference != null && refList.Contains(p.OriginalPurchaseReference)) ||
                             (p.ExternalReference != null && refList.Contains(p.ExternalReference))))
                .ToListAsync(ct))
                .Where(p => MatchesServiceType(p.ServiceType, st, parsedRefType))
                .ToList();

            if (prList.Count > 0)
            {
                hasPurchaseReturn = true;
                purchaseReturnAmount = prList.Sum(p => p.Amount);
            }
            else
            {
                var txPrList = (await dbContext.Transactions
                    .AsNoTracking()
                    .Where(t => t.TransactionType == FinancialTransactionType.PurchaseReturn &&
                                t.Status == FinancialTransactionStatus.Approved &&
                                (t.ReferenceId == sId || (t.ReferenceId != null && refList.Contains(t.ReferenceId))))
                    .ToListAsync(ct))
                    .Where(t => !parsedRefType.HasValue || !t.ReferenceType.HasValue || t.ReferenceType.Value == parsedRefType.Value)
                    .ToList();

                if (txPrList.Count > 0)
                {
                    hasPurchaseReturn = true;
                    purchaseReturnAmount = txPrList.Sum(t => t.Amount);
                }
            }

            return new BookingReturnCheckDto(hasSalesReturn, salesReturnAmount, hasPurchaseReturn, purchaseReturnAmount);
        }
    }
}
