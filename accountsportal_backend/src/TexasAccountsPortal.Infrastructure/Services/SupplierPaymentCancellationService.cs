using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Notifications;
using TexasAccountsPortal.Contracts.SupplierPayments;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class SupplierPaymentCancellationService : ISupplierPaymentCancellationService
    {
        private readonly IAccountsDbContext _db;
        private readonly ITransactionalExecutor _executor;
        private readonly ISalesPortalClient _salesClient;
        private readonly ILedgerNotificationService _ledgerNotificationService;
        private readonly IWalletNotificationService _walletNotificationService;
        private readonly IOutstandingNotificationService _outstandingNotificationService;

        public SupplierPaymentCancellationService(
            IAccountsDbContext db,
            ITransactionalExecutor executor,
            ISalesPortalClient salesClient,
            ILedgerNotificationService ledgerNotificationService,
            IWalletNotificationService walletNotificationService,
            IOutstandingNotificationService outstandingNotificationService)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            _salesClient = salesClient ?? throw new ArgumentNullException(nameof(salesClient));
            _ledgerNotificationService = ledgerNotificationService ?? throw new ArgumentNullException(nameof(ledgerNotificationService));
            _walletNotificationService = walletNotificationService ?? throw new ArgumentNullException(nameof(walletNotificationService));
            _outstandingNotificationService = outstandingNotificationService ?? throw new ArgumentNullException(nameof(outstandingNotificationService));
        }

        public static string NormalizeServiceType(string? serviceType)
        {
            var clean = (serviceType ?? string.Empty).Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
            return clean switch
            {
                "visa" or "visas" or "visa_application" or "visa_applications" => "Visa",
                "flight" or "flights" or "flight_booking" or "flight_bookings" => "Flight",
                "hotel" or "hotels" or "hotel_booking" or "hotel_bookings" => "Hotel",
                "holiday" or "holidays" or "holiday_package" or "holiday_packages" => "Holiday",
                "vfs" or "vfs_appointment" or "vfs_appointments" => "VFS",
                "transport" or "transportation" or "transportations" => "Transport",
                "other" or "others" or "other_service" or "other_services" => "Other",
                _ => string.IsNullOrWhiteSpace(serviceType) ? "Booking" : serviceType.Trim()
            };
        }

        public async Task<SupplierPaymentCancellationResponse> CreateRequestAsync(
            CreateSupplierPaymentCancellationRequest request,
            long actorUserId,
            bool isMasterAccountant,
            CancellationToken ct = default)
        {
            if (request == null || request.SupplierPaymentId <= 0)
            {
                throw new ArgumentException("Valid SupplierPaymentId is required.");
            }

            if (request.DirectApprove && !isMasterAccountant)
            {
                throw new UnauthorizedAccessException("Only a Master Accountant can directly approve supplier payment cancellations.");
            }

            var payment = await _db.SupplierPayments
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == request.SupplierPaymentId, ct);

            if (payment == null)
            {
                throw new KeyNotFoundException($"Supplier payment #{request.SupplierPaymentId} not found.");
            }

            var existingActive = await _db.SupplierPaymentCancellationRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(r =>
                    r.SupplierPaymentId == payment.Id &&
                    (r.Status == "Pending" || r.Status == "Approved"), ct);

            if (existingActive != null)
            {
                throw new InvalidOperationException(existingActive.Status == "Approved"
                    ? "This supplier payment has already been cancelled."
                    : "A cancellation request is already pending Master Accountant approval for this supplier payment.");
            }

            var validation = await ValidateEligibilityAsync(payment, ct);
            var actorName = await ResolveUserNameAsync(actorUserId, ct);
            var cleanReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();

            var entity = new SupplierPaymentCancellationRequest
            {
                DocumentNumber = "SPC-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(),
                SupplierPaymentId = payment.Id,
                SupplierPaymentDocumentNumber = payment.DocumentNumber,
                SupplierId = validation.Supplier.Id,
                SupplierName = validation.Supplier.Name,
                ServiceType = validation.CanonicalServiceType,
                ExternalReference = payment.ExternalReference!,
                BookingDocumentNumber = validation.BookingDocumentNumber,
                Amount = payment.Amount,
                PaymentMethod = payment.PaymentMethod.ToString(),
                Reason = cleanReason,
                Status = "Pending",
                RequestedByUserId = actorUserId,
                RequestedByName = actorName,
                RequestedAt = DateTime.UtcNow
            };

            if (request.DirectApprove && isMasterAccountant)
            {
                _db.Add(entity);
                await _db.SaveChangesAsync(ct);
                return await ApproveAsync(entity.Id, new ReviewSupplierPaymentCancellationRequest(cleanReason), actorUserId, ct);
            }

            _db.Add(entity);
            _db.Add(new AuditLog
            {
                ActorUserId = actorUserId,
                Action = "supplier_payment.cancellation_requested",
                EntityType = "SupplierPaymentCancellationRequest",
                EntityId = entity.DocumentNumber,
                NewState = $"Requested cancellation of supplier payment {payment.DocumentNumber} (#{payment.Id}) for {validation.Supplier.Name}: {payment.Amount:N3} BHD ({validation.CanonicalServiceType} #{payment.ExternalReference}). Reason: {cleanReason ?? "—"}",
                CorrelationId = payment.CorrelationId ?? Guid.NewGuid().ToString()
            });

            await _db.SaveChangesAsync(ct);
            return MapToResponse(entity);
        }

        public async Task<IReadOnlyList<SupplierPaymentCancellationResponse>> GetByBookingAsync(
            string serviceType,
            string externalReference,
            string? documentNumber = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(externalReference) && string.IsNullOrWhiteSpace(documentNumber))
            {
                return Array.Empty<SupplierPaymentCancellationResponse>();
            }

            var canonicalType = NormalizeServiceType(serviceType);
            var refSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(externalReference))
            {
                foreach (var candidate in TransactionReferenceTypeParser.BuildBookingCandidateRefs(canonicalType, externalReference.Trim()))
                {
                    refSet.Add(candidate);
                }
            }
            if (!string.IsNullOrWhiteSpace(documentNumber))
            {
                foreach (var candidate in TransactionReferenceTypeParser.BuildBookingCandidateRefs(canonicalType, documentNumber.Trim()))
                {
                    refSet.Add(candidate);
                }
            }

            var refList = refSet.ToList();
            var items = await _db.SupplierPaymentCancellationRequests
                .AsNoTracking()
                .Where(r => refList.Contains(r.ExternalReference) ||
                            (r.BookingDocumentNumber != null && refList.Contains(r.BookingDocumentNumber)))
                .OrderByDescending(r => r.RequestedAt)
                .ToListAsync(ct);

            var parsedRequested = TransactionReferenceTypeParser.Normalize(serviceType);
            if (parsedRequested.HasValue)
            {
                items = items.Where(r =>
                    string.IsNullOrWhiteSpace(r.ServiceType) ||
                    string.Equals(r.ServiceType, canonicalType, StringComparison.OrdinalIgnoreCase) ||
                    TransactionReferenceTypeParser.Normalize(r.ServiceType) == parsedRequested.Value
                ).ToList();
            }

            return items.Select(MapToResponse).ToList();
        }

        public async Task<SupplierPaymentCancellationListResponse> GetListAsync(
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

            var allBase = _db.SupplierPaymentCancellationRequests.AsNoTracking();
            var pendingCount = await allBase.CountAsync(r => r.Status == "Pending", ct);
            var pendingTotalAmount = await allBase
                .Where(r => r.Status == "Pending")
                .SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;
            var approvedCount = await allBase.CountAsync(r => r.Status == "Approved", ct);
            var rejectedCount = await allBase.CountAsync(r => r.Status == "Rejected", ct);

            var query = allBase;
            var normStatus = status?.Trim().ToLowerInvariant();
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

            if (!string.IsNullOrWhiteSpace(serviceType) && !string.Equals(serviceType, "All", StringComparison.OrdinalIgnoreCase))
            {
                var canonicalType = NormalizeServiceType(serviceType);
                query = query.Where(r => r.ServiceType == canonicalType);
            }

            var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
            if (startUtc.HasValue)
            {
                query = normStatus == "approved" || normStatus == "rejected"
                    ? query.Where(r => (r.ReviewedAt ?? r.RequestedAt) >= startUtc.Value)
                    : query.Where(r => r.RequestedAt >= startUtc.Value);
            }
            if (endUtc.HasValue)
            {
                query = normStatus == "approved" || normStatus == "rejected"
                    ? query.Where(r => (r.ReviewedAt ?? r.RequestedAt) <= endUtc.Value)
                    : query.Where(r => r.RequestedAt <= endUtc.Value);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLowerInvariant();
                query = query.Where(r =>
                    r.DocumentNumber.ToLower().Contains(term) ||
                    (r.SupplierPaymentDocumentNumber != null && r.SupplierPaymentDocumentNumber.ToLower().Contains(term)) ||
                    r.SupplierName.ToLower().Contains(term) ||
                    (r.BookingDocumentNumber != null && r.BookingDocumentNumber.ToLower().Contains(term)) ||
                    r.ExternalReference.ToLower().Contains(term) ||
                    r.RequestedByName.ToLower().Contains(term) ||
                    (r.Reason != null && r.Reason.ToLower().Contains(term)));
            }

            var totalCount = await query.CountAsync(ct);
            var items = await query
                .OrderByDescending(r => r.Status == "Pending")
                .ThenByDescending(r => r.RequestedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct);

            return new SupplierPaymentCancellationListResponse(
                Items: items.Select(MapToResponse).ToList(),
                TotalCount: totalCount,
                Page: page,
                PageSize: pageSize,
                Summary: new SupplierPaymentCancellationSummaryCounts(
                    PendingCount: pendingCount,
                    PendingTotalAmount: pendingTotalAmount,
                    ApprovedCount: approvedCount,
                    RejectedCount: rejectedCount)
            );
        }

        public Task<int> GetPendingCountAsync(CancellationToken ct = default)
            => _db.SupplierPaymentCancellationRequests.AsNoTracking().CountAsync(r => r.Status == "Pending", ct);

        public async Task<SupplierPaymentCancellationResponse> ApproveAsync(
            long id,
            ReviewSupplierPaymentCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default)
        {
            var preCheck = await _db.SupplierPaymentCancellationRequests
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == id, ct);

            if (preCheck == null)
            {
                throw new KeyNotFoundException($"Supplier payment cancellation request #{id} not found.");
            }
            if (!string.Equals(preCheck.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Cancellation request #{id} has already been {preCheck.Status.ToLowerInvariant()}.");
            }

            var prePayment = await _db.SupplierPayments
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == preCheck.SupplierPaymentId, ct);
            if (prePayment == null)
            {
                throw new KeyNotFoundException($"Supplier payment #{preCheck.SupplierPaymentId} not found.");
            }

            // Validate booking state outside DB transaction to avoid nested HTTP delays under locks,
            // then re-validate DB balances/statuses atomically inside transaction.
            await EnsureBookingNotClosedOrCancelledAsync(preCheck.ServiceType, preCheck.ExternalReference, preCheck.BookingDocumentNumber, ct);

            var result = await _executor.ExecuteInTransactionAsync(async (txCt) =>
            {
                var entity = await _db.SupplierPaymentCancellationRequests.FirstOrDefaultAsync(r => r.Id == id, txCt);
                if (entity == null)
                {
                    throw new KeyNotFoundException($"Supplier payment cancellation request #{id} not found.");
                }
                if (!string.Equals(entity.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Cancellation request #{id} has already been {entity.Status.ToLowerInvariant()}.");
                }

                var payment = await _db.SupplierPayments.FirstOrDefaultAsync(p => p.Id == entity.SupplierPaymentId, txCt);
                if (payment == null)
                {
                    throw new KeyNotFoundException($"Supplier payment #{entity.SupplierPaymentId} not found.");
                }

                if (payment.Status != FinancialTransactionStatus.Approved)
                {
                    throw new InvalidOperationException("Only approved supplier payments can be cancelled.");
                }

                if (payment.IsWalkIn || !payment.SupplierId.HasValue || payment.SupplierId.Value <= 0)
                {
                    throw new InvalidOperationException("Walk-in supplier payments cannot be cancelled into a supplier wallet.");
                }

                if (payment.PaymentMethod != PaymentMethod.Wallet && payment.PaymentMethod != PaymentMethod.Credit)
                {
                    throw new InvalidOperationException("Only Supplier Wallet or Credit payments can be cancelled into the supplier's wallet. Use Purchase Returns for Cash/Bank refunds.");
                }

                await EnsureNoPurchaseReturnOverlapAsync(payment, entity.BookingDocumentNumber, txCt);

                var supplier = await _db.FindAsync<Supplier>(new object[] { payment.SupplierId.Value }, txCt);
                if (supplier == null)
                {
                    throw new KeyNotFoundException($"Supplier #{payment.SupplierId.Value} not found.");
                }

                var reviewerName = await ResolveUserNameAsync(actorUserId, txCt);
                var effectiveReason = !string.IsNullOrWhiteSpace(request?.ReviewNote)
                    ? request!.ReviewNote!.Trim()
                    : entity.Reason;

                payment.Cancel(actorUserId, effectiveReason);

                if (payment.Amount > 0m)
                {
                    supplier.CreditWallet(payment.Amount);

                    if (!TransactionReferenceTypeParser.TryParse(payment.ServiceType, out var refType))
                    {
                        refType = TransactionReferenceType.SupplierPayment;
                    }

                    var candidateRefs = TransactionReferenceTypeParser.BuildBookingCandidateRefs(entity.ServiceType, payment.ExternalReference ?? entity.ExternalReference);
                    if (!string.IsNullOrWhiteSpace(entity.BookingDocumentNumber))
                    {
                        candidateRefs.Add(entity.BookingDocumentNumber.Trim());
                    }

                    var originalTx = await _db.Transactions
                        .AsNoTracking()
                        .Where(t => t.TransactionType == FinancialTransactionType.Outgoing &&
                                    t.Status == FinancialTransactionStatus.Approved &&
                                    t.SupplierId == supplier.Id &&
                                    t.Amount == payment.Amount &&
                                    t.ReferenceId != null &&
                                    candidateRefs.Contains(t.ReferenceId))
                        .OrderByDescending(t => t.Id)
                        .FirstOrDefaultAsync(txCt);

                    var desc = $"Supplier Payment Cancelled ({payment.DocumentNumber})";
                    if (!string.IsNullOrWhiteSpace(effectiveReason))
                    {
                        desc += $": {effectiveReason}";
                    }
                    if (desc.Length > 480)
                    {
                        desc = desc[..480];
                    }

                    var reversalTx = FinancialTransaction.Create(
                        transactionType: FinancialTransactionType.Incoming,
                        amount: payment.Amount,
                        paymentMethod: PaymentMethod.Wallet,
                        createdBy: entity.RequestedByUserId,
                        referenceType: refType,
                        referenceId: payment.ExternalReference ?? entity.ExternalReference,
                        description: desc,
                        supplierId: supplier.Id,
                        supplierName: supplier.Name,
                        originalTransactionId: originalTx?.Id,
                        returnReason: effectiveReason,
                        initialStatus: FinancialTransactionStatus.Pending
                    );
                    reversalTx.Approve(actorUserId);
                    reversalTx.BalanceAfter = supplier.Wallet;
                    _db.Add(reversalTx);
                }

                entity.Status = "Approved";
                entity.ReviewedByUserId = actorUserId;
                entity.ReviewedByName = reviewerName;
                entity.ReviewedAt = DateTime.UtcNow;
                entity.ReviewNote = string.IsNullOrWhiteSpace(request?.ReviewNote) ? null : request!.ReviewNote!.Trim();

                _db.Add(new AuditLog
                {
                    ActorUserId = actorUserId,
                    Action = "supplier_payment.cancelled",
                    EntityType = "SupplierPayment",
                    EntityId = payment.Id.ToString(),
                    NewState = JsonSerializer.Serialize(new
                    {
                        RequestId = entity.Id,
                        RequestDocNo = entity.DocumentNumber,
                        PaymentId = payment.Id,
                        PaymentDocNo = payment.DocumentNumber,
                        SupplierId = supplier.Id,
                        SupplierName = supplier.Name,
                        RecreditAmount = payment.Amount,
                        NewSupplierWallet = supplier.Wallet,
                        Reason = effectiveReason
                    }),
                    CorrelationId = payment.CorrelationId ?? Guid.NewGuid().ToString()
                });

                await _ledgerNotificationService.PublishLedgerChangedAsync(
                    referenceType: ReferenceTypes.SupplierPayment,
                    referenceId: payment.Id.ToString(),
                    supplierId: supplier.Id,
                    cancellationToken: txCt);

                await _walletNotificationService.PublishWalletChangedAsync(
                    referenceType: ReferenceTypes.SupplierPayment,
                    referenceId: payment.Id.ToString(),
                    ownerId: supplier.Id,
                    ownerType: "supplier",
                    cancellationToken: txCt);

                await _outstandingNotificationService.PublishOutstandingChangedAsync(
                    referenceType: ReferenceTypes.SupplierPayment,
                    referenceId: payment.Id.ToString(),
                    ownerId: supplier.Id,
                    ownerType: "supplier",
                    cancellationToken: txCt);

                await _db.SaveChangesAsync(txCt);
                return (Response: MapToResponse(entity), Payment: payment);
            }, ct);

            if (!_executor.HasActiveTransaction)
            {
                await _salesClient.NotifySupplierPaymentCancelledAsync(
                    result.Payment.Id,
                    result.Response.ServiceType,
                    result.Payment.ExternalReference ?? result.Response.ExternalReference,
                    result.Response.ReviewNote ?? result.Response.Reason,
                    ct);

                await SettlementApprovalService.NotifySupplierPaymentApprovedSafelyAsync(
                    _salesClient,
                    result.Response.ServiceType,
                    result.Payment.ExternalReference ?? result.Response.ExternalReference,
                    result.Payment.Id,
                    nameof(SupplierPaymentCancellationService));
            }

            return result.Response;
        }

        public async Task<SupplierPaymentCancellationResponse> RejectAsync(
            long id,
            ReviewSupplierPaymentCancellationRequest? request,
            long actorUserId,
            CancellationToken ct = default)
        {
            var entity = await _db.SupplierPaymentCancellationRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException($"Supplier payment cancellation request #{id} not found.");
            }

            if (!string.Equals(entity.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Cancellation request #{id} has already been {entity.Status.ToLowerInvariant()}.");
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
                Action = "supplier_payment.cancellation_rejected",
                EntityType = "SupplierPaymentCancellationRequest",
                EntityId = entity.Id.ToString(),
                NewState = $"Rejected cancellation request {entity.DocumentNumber} for payment #{entity.SupplierPaymentId} by {reviewerName}. Note: {entity.ReviewNote ?? "—"}",
                CorrelationId = Guid.NewGuid().ToString()
            });

            await _db.SaveChangesAsync(ct);
            return MapToResponse(entity);
        }

        private async Task<(Supplier Supplier, string CanonicalServiceType, string? BookingDocumentNumber)> ValidateEligibilityAsync(
            SupplierPayment payment,
            CancellationToken ct)
        {
            if (payment.Status != FinancialTransactionStatus.Approved)
            {
                throw new InvalidOperationException("Only approved supplier payments can be cancelled.");
            }

            if (string.IsNullOrWhiteSpace(payment.ExternalReference))
            {
                throw new InvalidOperationException("Only application-linked supplier cost payments can be cancelled here.");
            }

            if (payment.IsWalkIn || !payment.SupplierId.HasValue || payment.SupplierId.Value <= 0)
            {
                throw new InvalidOperationException("Cancellation is only available for non-walk-in registered suppliers.");
            }

            if (payment.PaymentMethod != PaymentMethod.Wallet && payment.PaymentMethod != PaymentMethod.Credit)
            {
                throw new InvalidOperationException("Only Supplier Wallet or Credit payments can be cancelled and recredited to the supplier's wallet. Use Purchase Returns for Cash/Bank refunds.");
            }

            var supplier = await _db.Suppliers
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == payment.SupplierId.Value, ct);
            if (supplier == null)
            {
                throw new KeyNotFoundException($"Supplier #{payment.SupplierId.Value} not found.");
            }

            var canonicalType = NormalizeServiceType(payment.ServiceType);
            var bookingDocNo = await EnsureBookingNotClosedOrCancelledAsync(canonicalType, payment.ExternalReference, null, ct);
            await EnsureNoPurchaseReturnOverlapAsync(payment, bookingDocNo, ct);

            return (supplier, canonicalType, bookingDocNo);
        }

        private async Task<string?> EnsureBookingNotClosedOrCancelledAsync(
            string canonicalServiceType,
            string externalReference,
            string? knownDocumentNumber,
            CancellationToken ct)
        {
            long.TryParse(externalReference, out var numericId);

            // Check local DealCancellationRequests (6 non-visa services)
            var existingDealCancel = await _db.DealCancellationRequests
                .AsNoTracking()
                .AnyAsync(d =>
                    d.Status == "Approved" &&
                    (d.ServiceType == canonicalServiceType || string.IsNullOrWhiteSpace(canonicalServiceType)) &&
                    ((numericId > 0 && d.EntityId == numericId) ||
                     d.DocumentNumber == externalReference ||
                     (knownDocumentNumber != null && d.DocumentNumber == knownDocumentNumber)), ct);

            if (existingDealCancel)
            {
                throw new InvalidOperationException("Cannot cancel a supplier payment after the booking has been Deal Cancelled.");
            }

            if (numericId <= 0)
            {
                return knownDocumentNumber;
            }

            string? processingStatus = null;
            bool isDealClosed = false;
            string? bookingDocNumber = knownDocumentNumber;

            switch (canonicalServiceType)
            {
                case "Visa":
                    var visa = await _salesClient.GetVisaApplicationByIdAsync(numericId, ct);
                    if (visa != null)
                    {
                        processingStatus = visa.ProcessingStatus;
                        isDealClosed = visa.IsDealClosed;
                        bookingDocNumber ??= visa.DocumentNumber;
                    }
                    break;
                case "Flight":
                    var fli = await _salesClient.GetFlightBookingByIdAsync(numericId, ct);
                    if (fli != null)
                    {
                        processingStatus = fli.ProcessingStatus;
                        isDealClosed = fli.IsDealClosed;
                        bookingDocNumber ??= fli.DocumentNumber;
                    }
                    break;
                case "Hotel":
                    var hot = await _salesClient.GetHotelBookingByIdAsync(numericId, ct);
                    if (hot != null)
                    {
                        processingStatus = hot.ProcessingStatus;
                        isDealClosed = hot.IsDealClosed;
                        bookingDocNumber ??= hot.DocumentNumber;
                    }
                    break;
                case "Holiday":
                    var hol = await _salesClient.GetHolidayPackageByIdAsync(numericId, ct);
                    if (hol != null)
                    {
                        processingStatus = hol.ProcessingStatus;
                        isDealClosed = hol.IsDealClosed;
                        bookingDocNumber ??= hol.DocumentNumber;
                    }
                    break;
                case "VFS":
                    var vfs = await _salesClient.GetVfsAppointmentByIdAsync(numericId, ct);
                    if (vfs != null)
                    {
                        processingStatus = vfs.ProcessingStatus;
                        isDealClosed = vfs.IsDealClosed;
                        bookingDocNumber ??= vfs.DocumentNumber;
                    }
                    break;
                case "Transport":
                    var trn = await _salesClient.GetTransportationByIdAsync(numericId, ct);
                    if (trn != null)
                    {
                        processingStatus = trn.ProcessingStatus;
                        isDealClosed = trn.IsDealClosed;
                        bookingDocNumber ??= trn.DocumentNumber;
                    }
                    break;
                case "Other":
                    var oth = await _salesClient.GetOtherServiceByIdAsync(numericId, ct);
                    if (oth != null)
                    {
                        processingStatus = oth.ProcessingStatus;
                        isDealClosed = oth.IsDealClosed;
                        bookingDocNumber ??= oth.DocumentNumber;
                    }
                    break;
            }

            if (isDealClosed)
            {
                throw new InvalidOperationException("Cannot cancel supplier payment because this deal is closed. Unlock the deal first.");
            }

            var normProc = (processingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace('_', ' ');
            if (normProc == "deal cancelled" || normProc == "rejected")
            {
                throw new InvalidOperationException($"Cannot cancel supplier payment because the booking status is already '{processingStatus}'.");
            }

            return bookingDocNumber;
        }

        private async Task EnsureNoPurchaseReturnOverlapAsync(
            SupplierPayment payment,
            string? bookingDocNo,
            CancellationToken ct)
        {
            var refSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(payment.ExternalReference))
            {
                foreach (var r in TransactionReferenceTypeParser.BuildBookingCandidateRefs(payment.ServiceType, payment.ExternalReference))
                {
                    refSet.Add(r);
                }
            }
            if (!string.IsNullOrWhiteSpace(bookingDocNo))
            {
                foreach (var r in TransactionReferenceTypeParser.BuildBookingCandidateRefs(payment.ServiceType, bookingDocNo))
                {
                    refSet.Add(r);
                }
            }

            var parsedType = TransactionReferenceTypeParser.Normalize(payment.ServiceType);

            var approvedPayments = await _db.SupplierPayments
                .AsNoTracking()
                .Where(p => p.Status == FinancialTransactionStatus.Approved &&
                            p.SupplierId == payment.SupplierId &&
                            ((p.ExternalReference != null && refSet.Contains(p.ExternalReference)) ||
                             (p.ReferenceNumber != null && refSet.Contains(p.ReferenceNumber))))
                .ToListAsync(ct);

            if (parsedType.HasValue)
            {
                approvedPayments = approvedPayments.Where(p =>
                    string.IsNullOrWhiteSpace(p.ServiceType) ||
                    string.Equals(p.ServiceType, payment.ServiceType, StringComparison.OrdinalIgnoreCase) ||
                    TransactionReferenceTypeParser.Normalize(p.ServiceType) == parsedType.Value
                ).ToList();
            }

            var purchaseReturns = await _db.PurchaseReturns
                .AsNoTracking()
                .Where(r => r.Status == FinancialTransactionStatus.Approved &&
                            r.SupplierId == payment.SupplierId &&
                            ((r.OriginalPurchaseReference != null && refSet.Contains(r.OriginalPurchaseReference)) ||
                             (r.ExternalReference != null && refSet.Contains(r.ExternalReference))))
                .ToListAsync(ct);

            if (parsedType.HasValue)
            {
                purchaseReturns = purchaseReturns.Where(r =>
                    string.IsNullOrWhiteSpace(r.ServiceType) ||
                    string.Equals(r.ServiceType, payment.ServiceType, StringComparison.OrdinalIgnoreCase) ||
                    TransactionReferenceTypeParser.Normalize(r.ServiceType) == parsedType.Value
                ).ToList();
            }

            var netRemaining = approvedPayments.Sum(p => p.Amount) - purchaseReturns.Sum(r => r.Amount);
            if (netRemaining + 0.0001m < payment.Amount)
            {
                throw new InvalidOperationException($"Cannot cancel full payment ({payment.Amount:N3} BHD) because approved Purchase Returns ({purchaseReturns.Sum(r => r.Amount):N3} BHD) already refunded part of this supplier cost.");
            }
        }

        private async Task<string> ResolveUserNameAsync(long userId, CancellationToken ct)
        {
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            return user?.Name ?? $"User #{userId}";
        }

        private static SupplierPaymentCancellationResponse MapToResponse(SupplierPaymentCancellationRequest r) => new(
            Id: r.Id,
            DocumentNumber: r.DocumentNumber,
            SupplierPaymentId: r.SupplierPaymentId,
            SupplierPaymentDocumentNumber: r.SupplierPaymentDocumentNumber,
            SupplierId: r.SupplierId,
            SupplierName: r.SupplierName,
            ServiceType: r.ServiceType,
            ExternalReference: r.ExternalReference,
            BookingDocumentNumber: r.BookingDocumentNumber,
            Amount: r.Amount,
            PaymentMethod: r.PaymentMethod,
            Reason: r.Reason,
            Status: r.Status,
            RequestedByUserId: r.RequestedByUserId,
            RequestedByName: r.RequestedByName,
            RequestedAt: r.RequestedAt,
            ReviewedByUserId: r.ReviewedByUserId,
            ReviewedByName: r.ReviewedByName,
            ReviewedAt: r.ReviewedAt,
            ReviewNote: r.ReviewNote);
    }
}
