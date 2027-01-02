using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.DealCancellations;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class DealCancellationService : IDealCancellationService
    {
        private readonly IAccountsDbContext _db;
        private readonly ISalesPortalClient _salesClient;
        private readonly IOperationalPortalClient? _operationalPortalClient;

        public DealCancellationService(
            IAccountsDbContext db,
            ISalesPortalClient salesClient,
            IOperationalPortalClient? operationalPortalClient = null)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _salesClient = salesClient ?? throw new ArgumentNullException(nameof(salesClient));
            _operationalPortalClient = operationalPortalClient;
        }

        public static string? NormalizeServiceType(string? serviceType)
        {
            var clean = (serviceType ?? string.Empty).Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
            return clean switch
            {
                "flight" or "flights" or "flight_booking" or "flight_bookings" => "Flight",
                "hotel" or "hotels" or "hotel_booking" or "hotel_bookings" => "Hotel",
                "holiday" or "holidays" or "holiday_package" or "holiday_packages" => "Holiday",
                "vfs" or "vfs_appointment" or "vfs_appointments" => "VFS",
                "transport" or "transportation" or "transportations" => "Transport",
                "other" or "others" or "other_service" or "other_services" => "Other",
                _ => null
            };
        }

        public async Task<DealCancellationResponse> CreateRequestAsync(
            CreateDealCancellationRequest request,
            long actorUserId,
            bool isMasterAccountant,
            CancellationToken ct = default)
        {
            var rawType = (request.ServiceType ?? string.Empty).Trim().ToLowerInvariant();
            if (rawType.Contains("visa"))
            {
                throw new ArgumentException("Visa deal cancellations must be submitted and approved in Operations Portal.");
            }

            var canonicalType = NormalizeServiceType(request.ServiceType);
            if (canonicalType is null || request.EntityId <= 0)
            {
                throw new ArgumentException("Valid serviceType (Flight, Hotel, Holiday, VFS, Transport, Other) and entityId are required.");
            }

            if (request.AdditionalDeduction < 0m)
            {
                throw new ArgumentException("Additional deduction cannot be negative.");
            }

            if (!isMasterAccountant && (request.DirectApprove || request.AdditionalDeduction > 0m))
            {
                throw new UnauthorizedAccessException("Only a Master Accountant can directly approve deal cancellations or set an additional deduction.");
            }

            var existingActive = await _db.DealCancellationRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(r =>
                    r.ServiceType == canonicalType &&
                    r.EntityId == request.EntityId &&
                    (r.Status == "Pending" || r.Status == "Approved"), ct);

            if (existingActive != null)
            {
                throw new InvalidOperationException(existingActive.Status == "Approved"
                    ? "This booking has already been deal cancelled."
                    : "A deal cancellation request is already pending Master Accountant approval for this booking.");
            }

            var booking = await LoadBookingSnapshotAsync(canonicalType, request.EntityId, ct);
            if (booking == null)
            {
                throw new KeyNotFoundException($"{canonicalType} booking #{request.EntityId} not found.");
            }

            if (booking.OperationClosed || booking.IsDealClosed)
            {
                throw new InvalidOperationException("Cannot deal cancel a closed booking.");
            }

            if (string.Equals(booking.ProcessingStatus, "deal cancelled", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(booking.ProcessingStatus, "deal_cancelled", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("This booking has already been deal cancelled.");
            }

            var normStatus = (booking.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace('_', ' ');
            var isCancellableStatus = normStatus is
                "" or
                "pending" or
                "pending approval" or
                "processing" or
                "in progress" or
                "under review" or
                "document update requested" or
                "documents resubmitted" or
                "operator work complete" or
                "govt portal processing" or
                "confirmed" or
                "approved" or
                "success" or
                "completed";

            if (!isCancellableStatus)
            {
                throw new InvalidOperationException($"Deal cancellation is not allowed while processing status is '{booking.ProcessingStatus}'.");
            }

            var payStatus = (booking.PaymentStatus ?? string.Empty).Trim().ToLowerInvariant();
            if (payStatus is not ("success" or "paid" or "verified"))
            {
                throw new InvalidOperationException("Payment must be verified before requesting a deal cancellation.");
            }

            bool isAgent = string.Equals(booking.ClientType, "agent", StringComparison.OrdinalIgnoreCase) ||
                           (!booking.HeadId.HasValue && booking.AgentId.HasValue);

            if (!isAgent && !booking.HeadId.HasValue)
            {
                throw new InvalidOperationException("Deal cancellation is only enabled when a Customer Head or Agent is linked to the booking.");
            }
            if (isAgent && !booking.AgentId.HasValue)
            {
                throw new InvalidOperationException("Linked Agent ID is missing on this booking.");
            }

            var approvedSupplierCost = await ComputeNetApprovedSupplierCostAsync(
                canonicalType,
                request.EntityId,
                booking.DocumentNumber,
                booking.LocalGovtFeesTotal,
                ct);

            var maxAllowedDeduction = Math.Max(0m, booking.PayableAmount - approvedSupplierCost);
            if (request.AdditionalDeduction > maxAllowedDeduction)
            {
                throw new ArgumentException($"Additional deduction ({request.AdditionalDeduction:N3} BHD) cannot exceed the remaining refundable amount ({maxAllowedDeduction:N3} BHD).");
            }

            var actorName = await ResolveUserNameAsync(actorUserId, ct);
            var cleanReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
            var appliedDeduction = isMasterAccountant && request.DirectApprove ? request.AdditionalDeduction : 0m;
            var estimatedRecredit = Math.Max(0m, booking.PayableAmount - approvedSupplierCost - appliedDeduction);

            var entity = new DealCancellationRequest
            {
                ServiceType = canonicalType,
                EntityId = request.EntityId,
                DocumentNumber = booking.DocumentNumber,
                ClientType = isAgent ? "agent" : "customer",
                HeadId = isAgent ? null : booking.HeadId,
                AgentId = isAgent ? booking.AgentId : null,
                RecipientName = booking.RecipientName,
                SalesmanName = booking.SalesmanName,
                PayableAmount = booking.PayableAmount,
                ApprovedSupplierCost = approvedSupplierCost,
                AdditionalDeduction = appliedDeduction,
                RecreditAmount = estimatedRecredit,
                Reason = cleanReason,
                Status = "Pending",
                RequestedByUserId = actorUserId,
                RequestedByName = actorName,
                RequestedAt = DateTime.UtcNow
            };

            if (isMasterAccountant && request.DirectApprove)
            {
                var execResult = await _salesClient.ExecuteDealCancelAsync(
                    canonicalType,
                    request.EntityId,
                    actorUserId,
                    cleanReason,
                    appliedDeduction,
                    ct);

                if (!execResult.Success)
                {
                    throw new InvalidOperationException(execResult.Message ?? "Failed to cancel deal and recredit in Sales Portal.");
                }

                entity.Status = "Approved";
                entity.ApprovedSupplierCost = execResult.ApprovedSupplierCost;
                entity.AdditionalDeduction = execResult.AdditionalDeduction;
                entity.RecreditAmount = execResult.RecreditedAmount;
                entity.ReviewedByUserId = actorUserId;
                entity.ReviewedByName = actorName;
                entity.ReviewedAt = DateTime.UtcNow;
                entity.ReviewNote = cleanReason;
            }

            _db.Add(entity);
            _db.Add(new AuditLog
            {
                ActorUserId = actorUserId,
                Action = entity.Status == "Approved" ? "DealCancellationDirectApproved" : "DealCancellationRequested",
                EntityType = "DealCancellationRequest",
                EntityId = $"{canonicalType}:{request.EntityId}",
                NewState = $"{canonicalType} #{request.EntityId} ({booking.DocumentNumber}) - {entity.Status}. Payable: {booking.PayableAmount:N3}, ApprovedCost: {entity.ApprovedSupplierCost:N3}, Deduction: {entity.AdditionalDeduction:N3}, Recredit: {entity.RecreditAmount:N3}",
                CorrelationId = Guid.NewGuid().ToString()
            });

            await _db.SaveChangesAsync(ct);
            return MapToResponse(entity);
        }

        public async Task<DealCancellationResponse?> GetByEntityAsync(
            string serviceType,
            long entityId,
            CancellationToken ct = default)
        {
            var canonicalType = NormalizeServiceType(serviceType);
            if (canonicalType is null || entityId <= 0)
            {
                return null;
            }

            var latest = await _db.DealCancellationRequests
                .AsNoTracking()
                .Where(r => r.ServiceType == canonicalType && r.EntityId == entityId)
                .OrderByDescending(r => r.Id)
                .FirstOrDefaultAsync(ct);

            return latest is null ? null : MapToResponse(latest);
        }

        public async Task<DealCancellationListResponse> GetListAsync(
            string? status = "Pending",
            string? serviceType = null,
            string? search = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            int page = 1,
            int pageSize = 50,
            CancellationToken ct = default)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 250);

            var hasServiceFilter = !string.IsNullOrWhiteSpace(serviceType) && !string.Equals(serviceType, "All", StringComparison.OrdinalIgnoreCase);
            var canonicalLocalType = hasServiceFilter ? NormalizeServiceType(serviceType) : null;
            var rawServiceNorm = (serviceType ?? string.Empty).Trim().ToLowerInvariant();
            var isVisaFilter = hasServiceFilter && rawServiceNorm is "visa" or "visas" or "visa_application";
            var includeLocal = !hasServiceFilter || canonicalLocalType != null;
            var includeOperationsVisa = _operationalPortalClient != null && (!hasServiceFilter || isVisaFilter);

            var mergeFetchLimit = Math.Clamp(page * pageSize, 1, 500);
            var normStatus = status?.Trim().ToLowerInvariant();

            Task<DealCancellationListResponse?> opsTask = includeOperationsVisa
                ? _operationalPortalClient!.GetDealCancellationsAsync(
                    status: status,
                    serviceType: "Visa",
                    search: search,
                    startDate: startDate,
                    endDate: endDate,
                    page: 1,
                    pageSize: mergeFetchLimit,
                    ct: ct)
                : Task.FromResult<DealCancellationListResponse?>(null);

            int localPendingCount = 0;
            decimal localPendingTotalAmount = 0m;
            int localApprovedCount = 0;
            int localRejectedCount = 0;
            int localTotalCount = 0;
            List<DealCancellationResponse> localResponses = new();

            if (includeLocal)
            {
                var allBase = _db.DealCancellationRequests.AsNoTracking();
                if (canonicalLocalType != null)
                {
                    allBase = allBase.Where(r => r.ServiceType == canonicalLocalType);
                }

                localPendingCount = await allBase.CountAsync(r => r.Status == "Pending", ct);
                localPendingTotalAmount = await allBase
                    .Where(r => r.Status == "Pending")
                    .SumAsync(r => (decimal?)r.RecreditAmount, ct) ?? 0m;
                localApprovedCount = await allBase.CountAsync(r => r.Status == "Approved", ct);
                localRejectedCount = await allBase.CountAsync(r => r.Status == "Rejected", ct);

                var query = allBase;
                if (!string.IsNullOrWhiteSpace(normStatus) && normStatus != "all")
                {
                    var matchedStatus = normStatus switch
                    {
                        "pending" => "Pending",
                        "approved" => "Approved",
                        "rejected" => "Rejected",
                        _ => status!.Trim()
                    };
                    query = query.Where(r => r.Status == matchedStatus);
                }

                var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
                if (startUtc.HasValue)
                {
                    query = normStatus is "approved" or "rejected"
                        ? query.Where(r => (r.ReviewedAt ?? r.RequestedAt) >= startUtc.Value)
                        : normStatus == "all"
                            ? query.Where(r => (r.Status == "Pending" ? r.RequestedAt : (r.ReviewedAt ?? r.RequestedAt)) >= startUtc.Value)
                            : query.Where(r => r.RequestedAt >= startUtc.Value);
                }
                if (endUtc.HasValue)
                {
                    query = normStatus is "approved" or "rejected"
                        ? query.Where(r => (r.ReviewedAt ?? r.RequestedAt) <= endUtc.Value)
                        : normStatus == "all"
                            ? query.Where(r => (r.Status == "Pending" ? r.RequestedAt : (r.ReviewedAt ?? r.RequestedAt)) <= endUtc.Value)
                            : query.Where(r => r.RequestedAt <= endUtc.Value);
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var term = search.Trim().ToLowerInvariant();
                    query = query.Where(r =>
                        (r.DocumentNumber != null && r.DocumentNumber.ToLower().Contains(term)) ||
                        r.RecipientName.ToLower().Contains(term) ||
                        (r.SalesmanName != null && r.SalesmanName.ToLower().Contains(term)) ||
                        r.RequestedByName.ToLower().Contains(term) ||
                        (r.Reason != null && r.Reason.ToLower().Contains(term)));
                }

                localTotalCount = await query.CountAsync(ct);

                var orderedLocalQuery = normStatus is "approved" or "rejected"
                    ? query.OrderByDescending(r => r.ReviewedAt ?? r.RequestedAt).ThenByDescending(r => r.Id)
                    : query.OrderByDescending(r => r.Status == "Pending")
                           .ThenByDescending(r => r.Status == "Pending" ? r.RequestedAt : (r.ReviewedAt ?? r.RequestedAt))
                           .ThenByDescending(r => r.Id);

                var localEntities = await orderedLocalQuery
                    .Take(mergeFetchLimit)
                    .ToListAsync(ct);

                localResponses = localEntities.Select(MapToResponse).ToList();
            }

            var opsResult = await opsTask;
            var opsItems = opsResult?.Items != null
                ? opsResult.Items.Select(item => item with { IsReadOnly = true, SourcePortal = "operations" }).ToList()
                : new List<DealCancellationResponse>();

            var merged = new List<DealCancellationResponse>(localResponses.Count + opsItems.Count);
            merged.AddRange(localResponses);
            merged.AddRange(opsItems);

            var sortedMerged = (normStatus is "approved" or "rejected"
                ? merged
                    .OrderByDescending(r => r.ReviewedAt ?? r.RequestedAt)
                    .ThenByDescending(r => r.Id)
                : merged
                    .OrderByDescending(r => string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(r => string.Equals(r.Status, "Pending", StringComparison.OrdinalIgnoreCase)
                        ? r.RequestedAt
                        : (r.ReviewedAt ?? r.RequestedAt))
                    .ThenByDescending(r => r.Id))
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            var opsSummary = opsResult?.Summary;
            var totalCount = localTotalCount + (opsResult?.TotalCount ?? 0);

            return new DealCancellationListResponse(
                Items: sortedMerged,
                TotalCount: totalCount,
                Page: page,
                PageSize: pageSize,
                Summary: new DealCancellationSummaryCounts(
                    PendingCount: localPendingCount + (opsSummary?.PendingCount ?? 0),
                    PendingTotalAmount: localPendingTotalAmount + (opsSummary?.PendingTotalAmount ?? 0m),
                    ApprovedCount: localApprovedCount + (opsSummary?.ApprovedCount ?? 0),
                    RejectedCount: localRejectedCount + (opsSummary?.RejectedCount ?? 0))
            );
        }

        public Task<int> GetPendingCountAsync(CancellationToken ct = default)
            => _db.DealCancellationRequests.AsNoTracking().CountAsync(r => r.Status == "Pending", ct);

        public async Task<DealCancellationResponse> ApproveAsync(
            long id,
            ReviewDealCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default)
        {
            var entity = await _db.DealCancellationRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException($"Deal cancellation request #{id} not found.");
            }

            if (!string.Equals(entity.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Request #{id} has already been {entity.Status.ToLowerInvariant()}.");
            }

            var additionalDeduction = request?.AdditionalDeduction ?? 0m;
            if (additionalDeduction < 0m)
            {
                throw new ArgumentException("Additional deduction cannot be negative.");
            }

            // Re-verify latest approved supplier cost from Accounts DB before final approval
            var latestSupplierCost = await ComputeNetApprovedSupplierCostAsync(
                entity.ServiceType,
                entity.EntityId,
                entity.DocumentNumber,
                0m,
                ct);
            var effectiveSupplierCost = Math.Max(entity.ApprovedSupplierCost, latestSupplierCost);
            var maxAllowedDeduction = Math.Max(0m, entity.PayableAmount - effectiveSupplierCost);

            if (additionalDeduction > maxAllowedDeduction)
            {
                throw new ArgumentException($"Additional deduction ({additionalDeduction:N3} BHD) cannot exceed the remaining refundable amount ({maxAllowedDeduction:N3} BHD).");
            }

            var reviewerName = await ResolveUserNameAsync(actorUserId, ct);
            var effectiveReason = !string.IsNullOrWhiteSpace(request?.ReviewNote)
                ? request!.ReviewNote!.Trim()
                : entity.Reason;

            var execResult = await _salesClient.ExecuteDealCancelAsync(
                entity.ServiceType,
                entity.EntityId,
                actorUserId,
                effectiveReason,
                additionalDeduction,
                ct);

            if (!execResult.Success)
            {
                throw new InvalidOperationException(execResult.Message ?? "Failed to cancel deal and recredit in Sales Portal.");
            }

            entity.Status = "Approved";
            entity.ApprovedSupplierCost = execResult.ApprovedSupplierCost;
            entity.AdditionalDeduction = execResult.AdditionalDeduction;
            entity.RecreditAmount = execResult.RecreditedAmount;
            entity.ReviewedByUserId = actorUserId;
            entity.ReviewedByName = reviewerName;
            entity.ReviewedAt = DateTime.UtcNow;
            entity.ReviewNote = string.IsNullOrWhiteSpace(request?.ReviewNote) ? null : request!.ReviewNote!.Trim();

            _db.Add(new AuditLog
            {
                ActorUserId = actorUserId,
                Action = "DealCancellationApproved",
                EntityType = "DealCancellationRequest",
                EntityId = entity.Id.ToString(),
                NewState = $"Approved {entity.ServiceType} #{entity.EntityId} ({entity.DocumentNumber}). Recredited {execResult.RecreditedAmount:N3} BHD (Payable {entity.PayableAmount:N3} - Cost {execResult.ApprovedSupplierCost:N3} - Deduction {execResult.AdditionalDeduction:N3}) to {entity.ClientType} '{entity.RecipientName}'.",
                CorrelationId = Guid.NewGuid().ToString()
            });

            await _db.SaveChangesAsync(ct);
            return MapToResponse(entity);
        }

        public async Task<DealCancellationResponse> RejectAsync(
            long id,
            ReviewDealCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default)
        {
            var entity = await _db.DealCancellationRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException($"Deal cancellation request #{id} not found.");
            }

            if (!string.Equals(entity.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Request #{id} has already been {entity.Status.ToLowerInvariant()}.");
            }

            var reviewerName = await ResolveUserNameAsync(actorUserId, ct);

            entity.Status = "Rejected";
            entity.ReviewedByUserId = actorUserId;
            entity.ReviewedByName = reviewerName;
            entity.ReviewedAt = DateTime.UtcNow;
            entity.ReviewNote = string.IsNullOrWhiteSpace(request?.ReviewNote) ? null : request!.ReviewNote!.Trim();

            _db.Add(new AuditLog
            {
                ActorUserId = actorUserId,
                Action = "DealCancellationRejected",
                EntityType = "DealCancellationRequest",
                EntityId = entity.Id.ToString(),
                NewState = $"Rejected deal cancellation for {entity.ServiceType} #{entity.EntityId} ({entity.DocumentNumber}) by {reviewerName}. Note: {entity.ReviewNote ?? "—"}",
                CorrelationId = Guid.NewGuid().ToString()
            });

            await _db.SaveChangesAsync(ct);
            return MapToResponse(entity);
        }

        private async Task<decimal> ComputeNetApprovedSupplierCostAsync(
            string serviceType,
            long entityId,
            string? documentNumber,
            decimal localGovtFeesFallback,
            CancellationToken ct)
        {
            var parsedRefType = TransactionReferenceTypeParser.Normalize(serviceType);
            var refSet = TransactionReferenceTypeParser.BuildBookingCandidateRefs(serviceType, entityId.ToString());
            if (!string.IsNullOrWhiteSpace(documentNumber))
            {
                refSet.Add(documentNumber.Trim());
            }
            var refList = refSet.ToList();

            var filteredPayments = await _db.SupplierPayments
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                            ((p.ExternalReference != null && refList.Contains(p.ExternalReference)) ||
                             (p.ReferenceNumber != null && refList.Contains(p.ReferenceNumber))))
                .ToListAsync(ct);

            if (parsedRefType.HasValue)
            {
                filteredPayments = filteredPayments.Where(p =>
                    string.IsNullOrWhiteSpace(p.ServiceType) ||
                    string.Equals(p.ServiceType, serviceType, StringComparison.OrdinalIgnoreCase) ||
                    TransactionReferenceTypeParser.Normalize(p.ServiceType) == parsedRefType.Value
                ).ToList();
            }

            var filteredPRs = await _db.PurchaseReturns
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                            ((p.OriginalPurchaseReference != null && refList.Contains(p.OriginalPurchaseReference)) ||
                             (p.ExternalReference != null && refList.Contains(p.ExternalReference))))
                .ToListAsync(ct);

            if (parsedRefType.HasValue)
            {
                filteredPRs = filteredPRs.Where(p =>
                    string.IsNullOrWhiteSpace(p.ServiceType) ||
                    string.Equals(p.ServiceType, serviceType, StringComparison.OrdinalIgnoreCase) ||
                    TransactionReferenceTypeParser.Normalize(p.ServiceType) == parsedRefType.Value
                ).ToList();
            }

            var netAccountsApproved = Math.Max(0m, filteredPayments.Sum(p => p.Amount) - filteredPRs.Sum(p => p.Amount));
            return Math.Max(netAccountsApproved, localGovtFeesFallback);
        }

        private async Task<string> ResolveUserNameAsync(long userId, CancellationToken ct)
        {
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            return user?.Name ?? $"User #{userId}";
        }

        private sealed record BookingDealSnapshot(
            string? DocumentNumber,
            string? ClientType,
            long? HeadId,
            long? AgentId,
            string RecipientName,
            string? SalesmanName,
            decimal PayableAmount,
            decimal LocalGovtFeesTotal,
            string? ProcessingStatus,
            string? PaymentStatus,
            bool IsDealClosed,
            bool OperationClosed
        );

        private async Task<BookingDealSnapshot?> LoadBookingSnapshotAsync(string serviceType, long id, CancellationToken ct)
        {
            long salesmanUserId = 0;
            string? docNumber = null;
            string? clientType = null;
            long? headId = null;
            string? headName = null;
            long? agentId = null;
            string? agentName = null;
            decimal payableAmount = 0m;
            decimal localGovtFees = 0m;
            string? processingStatus = null;
            string? paymentStatus = null;
            bool isDealClosed = false;
            bool operationClosed = false;

            switch (serviceType)
            {
                case "Flight":
                    var fli = await _salesClient.GetFlightBookingByIdAsync(id, ct);
                    if (fli == null) return null;
                    salesmanUserId = fli.UserId;
                    docNumber = fli.DocumentNumber;
                    clientType = fli.ClientType;
                    headId = fli.HeadId;
                    headName = fli.HeadName;
                    agentId = fli.AgentId;
                    agentName = fli.Agent;
                    payableAmount = fli.PayableAmount;
                    processingStatus = fli.ProcessingStatus;
                    paymentStatus = fli.PaymentStatus;
                    isDealClosed = fli.IsDealClosed;
                    operationClosed = fli.OperationClosed;
                    break;

                case "Hotel":
                    var hot = await _salesClient.GetHotelBookingByIdAsync(id, ct);
                    if (hot == null) return null;
                    salesmanUserId = hot.UserId;
                    docNumber = hot.DocumentNumber;
                    clientType = hot.ClientType;
                    headId = hot.HeadId;
                    headName = hot.HeadName;
                    agentId = hot.AgentId;
                    agentName = hot.Agent;
                    payableAmount = hot.PayableAmount;
                    processingStatus = hot.ProcessingStatus;
                    paymentStatus = hot.PaymentStatus;
                    isDealClosed = hot.IsDealClosed;
                    operationClosed = hot.OperationClosed;
                    break;

                case "VFS":
                    var vfs = await _salesClient.GetVfsAppointmentByIdAsync(id, ct);
                    if (vfs == null) return null;
                    salesmanUserId = vfs.CreatedBy;
                    docNumber = vfs.DocumentNumber;
                    clientType = vfs.ClientType;
                    headId = vfs.HeadId;
                    headName = vfs.HeadName;
                    agentId = vfs.AgentId;
                    agentName = vfs.Agent;
                    payableAmount = vfs.PayableAmount;
                    processingStatus = vfs.ProcessingStatus;
                    paymentStatus = vfs.PaymentStatus;
                    isDealClosed = vfs.IsDealClosed;
                    operationClosed = vfs.OperationClosed;
                    if (vfs.GovtFees != null)
                    {
                        localGovtFees = vfs.GovtFees
                            .Where(f => f.AccountsPaymentId.HasValue ||
                                        string.Equals(f.Status, "verified", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(f.Status, "paid", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(f.Status, "approved", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(f.Status, "posted", StringComparison.OrdinalIgnoreCase))
                            .Sum(f => f.Amount);
                    }
                    break;

                case "Holiday":
                    var hol = await _salesClient.GetHolidayPackageByIdAsync(id, ct);
                    if (hol == null) return null;
                    salesmanUserId = hol.CreatedBy;
                    docNumber = hol.DocumentNumber;
                    clientType = hol.ClientType;
                    headId = hol.HeadId;
                    headName = hol.HeadName;
                    agentId = hol.AgentId;
                    agentName = hol.Agent;
                    payableAmount = hol.PayableAmount;
                    processingStatus = hol.ProcessingStatus;
                    paymentStatus = hol.PaymentStatus;
                    isDealClosed = hol.IsDealClosed;
                    operationClosed = hol.OperationClosed;
                    break;

                case "Transport":
                    var trn = await _salesClient.GetTransportationByIdAsync(id, ct);
                    if (trn == null) return null;
                    salesmanUserId = trn.CreatedBy;
                    docNumber = trn.DocumentNumber;
                    clientType = trn.ClientType;
                    headId = trn.HeadId;
                    headName = trn.HeadName;
                    agentId = trn.AgentId;
                    agentName = trn.Agent;
                    payableAmount = trn.PayableAmount;
                    processingStatus = trn.ProcessingStatus;
                    paymentStatus = trn.PaymentStatus;
                    isDealClosed = trn.IsDealClosed;
                    operationClosed = trn.OperationClosed;
                    break;

                case "Other":
                    var oth = await _salesClient.GetOtherServiceByIdAsync(id, ct);
                    if (oth == null) return null;
                    salesmanUserId = oth.CreatedBy;
                    docNumber = oth.DocumentNumber;
                    clientType = oth.ClientType;
                    headId = oth.HeadId;
                    headName = oth.HeadName;
                    agentId = oth.AgentId;
                    agentName = oth.Agent;
                    payableAmount = oth.PayableAmount;
                    processingStatus = oth.ProcessingStatus;
                    paymentStatus = oth.PaymentStatus;
                    isDealClosed = oth.IsDealClosed;
                    operationClosed = oth.OperationClosed;
                    break;

                default:
                    return null;
            }

            bool isAgent = string.Equals(clientType, "agent", StringComparison.OrdinalIgnoreCase) ||
                           (!headId.HasValue && agentId.HasValue);

            string recipientName;
            if (isAgent)
            {
                if (!string.IsNullOrWhiteSpace(agentName))
                {
                    recipientName = agentName;
                }
                else if (agentId.HasValue)
                {
                    var ag = await _db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId.Value, ct);
                    recipientName = ag != null ? ag.GetFullName() : $"Agent #{agentId.Value}";
                }
                else
                {
                    recipientName = "Agent";
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(headName))
                {
                    recipientName = headName;
                }
                else if (headId.HasValue)
                {
                    try
                    {
                        var hd = await _salesClient.GetHeadByIdAsync(headId.Value, ct);
                        var full = hd != null ? $"{hd.FirstName} {hd.LastName}".Trim() : null;
                        recipientName = !string.IsNullOrWhiteSpace(full) ? full! : $"Head #{headId.Value}";
                    }
                    catch
                    {
                        recipientName = $"Head #{headId.Value}";
                    }
                }
                else
                {
                    recipientName = "Customer Head";
                }
            }

            string? salesmanName = null;
            if (salesmanUserId > 0)
            {
                try
                {
                    var salesUsers = await _salesClient.GetSalesUsersAsync(ct);
                    salesmanName = salesUsers.FirstOrDefault(u => u.Id == salesmanUserId)?.Name;
                }
                catch { }
            }

            return new BookingDealSnapshot(
                DocumentNumber: docNumber,
                ClientType: clientType,
                HeadId: headId,
                AgentId: agentId,
                RecipientName: recipientName,
                SalesmanName: salesmanName,
                PayableAmount: payableAmount,
                LocalGovtFeesTotal: localGovtFees,
                ProcessingStatus: processingStatus,
                PaymentStatus: paymentStatus,
                IsDealClosed: isDealClosed,
                OperationClosed: operationClosed);
        }

        private static DealCancellationResponse MapToResponse(DealCancellationRequest r) => new(
            Id: r.Id,
            ServiceType: r.ServiceType,
            EntityId: r.EntityId,
            DocumentNumber: r.DocumentNumber,
            ClientType: r.ClientType,
            HeadId: r.HeadId,
            AgentId: r.AgentId,
            RecipientName: r.RecipientName,
            SalesmanName: r.SalesmanName,
            PayableAmount: r.PayableAmount,
            ApprovedSupplierCost: r.ApprovedSupplierCost,
            AdditionalDeduction: r.AdditionalDeduction,
            RecreditAmount: r.RecreditAmount,
            Reason: r.Reason,
            Status: r.Status,
            RequestedByUserId: r.RequestedByUserId,
            RequestedByName: r.RequestedByName,
            RequestedAt: r.RequestedAt,
            ReviewedByUserId: r.ReviewedByUserId,
            ReviewedByName: r.ReviewedByName,
            ReviewedAt: r.ReviewedAt,
            ReviewNote: r.ReviewNote,
            IsReadOnly: false,
            SourcePortal: "accounts");
    }
}
