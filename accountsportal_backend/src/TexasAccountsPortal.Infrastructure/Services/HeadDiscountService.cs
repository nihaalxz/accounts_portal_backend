using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.HeadDiscounts;
using TexasAccountsPortal.Contracts.Notifications;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class HeadDiscountService : IHeadDiscountService
    {
        private readonly IAccountsDbContext _db;
        private readonly ITransactionalExecutor _transact;
        private readonly IDocumentNumberGenerator _documentNumberGenerator;
        private readonly IIdempotencyRecoveryStore _idempotencyStore;
        private readonly ILedgerNotificationService _ledgerNotificationService;
        private readonly ISalesPortalClient? _salesPortalClient;

        public HeadDiscountService(
            IAccountsDbContext db,
            ITransactionalExecutor transact,
            IDocumentNumberGenerator documentNumberGenerator,
            IIdempotencyRecoveryStore idempotencyStore,
            ILedgerNotificationService ledgerNotificationService,
            ISalesPortalClient? salesPortalClient = null)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _transact = transact ?? throw new ArgumentNullException(nameof(transact));
            _documentNumberGenerator = documentNumberGenerator ?? throw new ArgumentNullException(nameof(documentNumberGenerator));
            _idempotencyStore = idempotencyStore ?? throw new ArgumentNullException(nameof(idempotencyStore));
            _ledgerNotificationService = ledgerNotificationService ?? throw new ArgumentNullException(nameof(ledgerNotificationService));
            _salesPortalClient = salesPortalClient;
        }

        public async Task<HeadDiscountResponse> CreateAsync(
            CreateHeadDiscountRequest request,
            long actorUserId,
            string? idempotencyKey,
            CancellationToken ct = default)
        {
            if (request == null)
                throw new ArgumentException("Request body is required.");

            var normalizedRecipient = NormalizeRecipientType(request.RecipientType);
            if (request.RecipientId <= 0)
                throw new ArgumentException("Valid customer head or agent ID is required.");
            if (request.Amount <= 0m)
                throw new ArgumentException("Discount amount must be greater than zero.");
            if (string.IsNullOrWhiteSpace(request.Description))
                throw new ArgumentException("Discount description is required.");

            var idempotencyId = string.IsNullOrWhiteSpace(idempotencyKey) ? null : $"CreateHeadDiscount:{idempotencyKey.Trim()}";
            if (idempotencyId != null)
            {
                var existing = await _idempotencyStore.GetRecordAsync(idempotencyId, ct);
                if (existing != null)
                {
                    if (existing.Status == "completed" && !string.IsNullOrWhiteSpace(existing.ResponseBody))
                    {
                        var cached = JsonSerializer.Deserialize<HeadDiscountResponse>(existing.ResponseBody);
                        if (cached != null) return cached;
                    }
                    throw new InvalidOperationException("This head discount submission is already in progress.");
                }

                await _idempotencyStore.CreatePendingRecordAsync(
                    id: idempotencyId,
                    scope: "CreateHeadDiscount",
                    key: idempotencyKey!.Trim(),
                    requestHash: string.Empty,
                    payload: JsonSerializer.Serialize(request),
                    cancellationToken: ct);
            }

            try
            {
                string recipientName = await ResolveRecipientNameAsync(normalizedRecipient, request.RecipientId, ct);

                var actorUser = actorUserId > 0
                    ? await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == actorUserId, ct)
                    : null;
                bool isMaster = actorUser != null && actorUser.IsMasterAccountant();

                var docNo = await _documentNumberGenerator.GenerateDocumentNumberAsync("TXSDISC", "Seq_HeadDiscountDocNo", ct);

                var discount = await _transact.ExecuteInTransactionAsync(async innerCt =>
                {
                    var entity = HeadDiscount.Create(
                        documentNumber: docNo,
                        recipientType: normalizedRecipient,
                        recipientId: request.RecipientId,
                        recipientName: recipientName,
                        amount: request.Amount,
                        description: request.Description,
                        requestedByUserId: actorUserId > 0 ? actorUserId : 1L,
                        reference: request.Reference,
                        notes: request.Notes);

                    _db.Add(entity);
                    await _db.SaveChangesAsync(innerCt);

                    if (isMaster)
                    {
                        await ApplyApprovalEffectsAsync(entity, actorUserId, innerCt);
                        await _db.SaveChangesAsync(innerCt);
                    }
                    else
                    {
                        _db.Add(new AuditLog
                        {
                            ActorUserId = actorUserId > 0 ? actorUserId : 1L,
                            Action = "head_discount.submitted",
                            EntityType = "HeadDiscount",
                            EntityId = entity.Id.ToString(),
                            NewState = JsonSerializer.Serialize(entity),
                            CorrelationId = entity.CorrelationId
                        });
                        await _db.SaveChangesAsync(innerCt);
                    }

                    return entity;
                }, ct);

                await PublishNotificationSafeAsync(discount, ct);

                var result = await BuildResponseAsync(discount, ct);
                if (idempotencyId != null)
                {
                    await _idempotencyStore.CompleteRecordAsync(idempotencyId, 200, JsonSerializer.Serialize(result), ct);
                }

                return result;
            }
            catch
            {
                if (idempotencyId != null)
                {
                    await _idempotencyStore.RemovePendingRecordAsync(idempotencyId, ct);
                }
                throw;
            }
        }

        public async Task<IEnumerable<HeadDiscountResponse>> GetListAsync(
            string? status = null,
            string? recipientType = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            int? page = null,
            int? pageSize = null,
            CancellationToken ct = default)
        {
            var query = _db.HeadDiscounts.AsNoTracking().AsQueryable();

            var normStatus = status?.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(normStatus) && normStatus != "all")
            {
                if (Enum.TryParse<FinancialTransactionStatus>(normStatus, true, out var parsedStatus))
                {
                    query = query.Where(d => d.Status == parsedStatus);
                }
            }

            if (!string.IsNullOrWhiteSpace(recipientType) && !recipientType.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var parsedRec = NormalizeRecipientType(recipientType);
                query = query.Where(d => d.RecipientType == parsedRec);
            }

            var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
            if (startUtc.HasValue)
            {
                query = normStatus == "approved"
                    ? query.Where(d => (d.ApprovedAt ?? d.RequestedAt) >= startUtc.Value)
                    : normStatus == "rejected"
                        ? query.Where(d => (d.RejectedAt ?? d.RequestedAt) >= startUtc.Value)
                        : query.Where(d => d.RequestedAt >= startUtc.Value);
            }
            if (endUtc.HasValue)
            {
                query = normStatus == "approved"
                    ? query.Where(d => (d.ApprovedAt ?? d.RequestedAt) <= endUtc.Value)
                    : normStatus == "rejected"
                        ? query.Where(d => (d.RejectedAt ?? d.RequestedAt) <= endUtc.Value)
                        : query.Where(d => d.RequestedAt <= endUtc.Value);
            }

            IQueryable<HeadDiscount> ordered = query.OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id);
            if (page.HasValue || pageSize.HasValue)
            {
                var safePage = Math.Max(1, page ?? 1);
                var safeSize = Math.Clamp(pageSize ?? 100, 1, 1000);
                ordered = ordered.Skip((safePage - 1) * safeSize).Take(safeSize);
            }

            var items = await ordered.ToListAsync(ct);
            if (!items.Any()) return Array.Empty<HeadDiscountResponse>();

            var userIds = items
                .SelectMany(d => new[] { d.RequestedByUserId, d.ApprovedByUserId ?? 0, d.RejectedByUserId ?? 0 })
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            var userNames = await _db.Users
                .AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.Name, ct);

            return items.Select(d => MapToResponse(d, userNames));
        }

        public async Task<HeadDiscountResponse?> GetByIdAsync(long id, CancellationToken ct = default)
        {
            var discount = await _db.HeadDiscounts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
            if (discount == null) return null;
            return await BuildResponseAsync(discount, ct);
        }

        public async Task<HeadDiscountResponse> ApproveAsync(
            long id,
            long actorUserId,
            string? idempotencyKey,
            string? rowVersion,
            CancellationToken ct = default)
        {
            var idempotencyId = string.IsNullOrWhiteSpace(idempotencyKey) ? null : $"ApproveHeadDiscount:{id}:{idempotencyKey.Trim()}";
            if (idempotencyId != null)
            {
                var existing = await _idempotencyStore.GetRecordAsync(idempotencyId, ct);
                if (existing != null)
                {
                    if (existing.Status == "completed" && !string.IsNullOrWhiteSpace(existing.ResponseBody))
                    {
                        var cached = JsonSerializer.Deserialize<HeadDiscountResponse>(existing.ResponseBody);
                        if (cached != null) return cached;
                    }
                    throw new InvalidOperationException("Approval for this head discount is already in progress.");
                }

                await _idempotencyStore.CreatePendingRecordAsync(
                    id: idempotencyId,
                    scope: "ApproveHeadDiscount",
                    key: idempotencyKey!.Trim(),
                    requestHash: string.Empty,
                    payload: string.Empty,
                    cancellationToken: ct);
            }

            try
            {
                var approved = await _transact.ExecuteInTransactionAsync(async innerCt =>
                {
                    var discount = await _db.HeadDiscounts.FirstOrDefaultAsync(d => d.Id == id, innerCt);
                    if (discount == null)
                        throw new KeyNotFoundException($"Head discount #{id} not found.");

                    if (discount.Status != FinancialTransactionStatus.Pending)
                        throw new InvalidOperationException($"Only pending head discounts can be approved. Current status: {discount.Status}.");

                    if (!string.IsNullOrWhiteSpace(rowVersion) && discount.RowVersion.Length > 0)
                    {
                        var currentVersion = Convert.ToBase64String(discount.RowVersion);
                        if (!string.Equals(currentVersion, rowVersion.Trim(), StringComparison.Ordinal))
                        {
                            throw new DbUpdateConcurrencyException("The head discount record has been modified by another user.");
                        }
                    }

                    await ApplyApprovalEffectsAsync(discount, actorUserId, innerCt);
                    await _db.SaveChangesAsync(innerCt);
                    return discount;
                }, ct);

                await PublishNotificationSafeAsync(approved, ct);

                var response = await BuildResponseAsync(approved, ct);
                if (idempotencyId != null)
                {
                    await _idempotencyStore.CompleteRecordAsync(idempotencyId, 200, JsonSerializer.Serialize(response), ct);
                }
                return response;
            }
            catch
            {
                if (idempotencyId != null)
                {
                    await _idempotencyStore.RemovePendingRecordAsync(idempotencyId, ct);
                }
                throw;
            }
        }

        public async Task<HeadDiscountResponse> RejectAsync(
            long id,
            long actorUserId,
            string? reason,
            CancellationToken ct = default)
        {
            var rejected = await _transact.ExecuteInTransactionAsync(async innerCt =>
            {
                var discount = await _db.HeadDiscounts.FirstOrDefaultAsync(d => d.Id == id, innerCt);
                if (discount == null)
                    throw new KeyNotFoundException($"Head discount #{id} not found.");

                if (discount.Status != FinancialTransactionStatus.Pending)
                    throw new InvalidOperationException($"Only pending head discounts can be rejected. Current status: {discount.Status}.");

                discount.Reject(actorUserId > 0 ? actorUserId : 1L, reason);

                _db.Add(new AuditLog
                {
                    ActorUserId = actorUserId > 0 ? actorUserId : 1L,
                    Action = "head_discount.rejected",
                    EntityType = "HeadDiscount",
                    EntityId = discount.Id.ToString(),
                    NewState = JsonSerializer.Serialize(discount),
                    CorrelationId = discount.CorrelationId
                });

                await _db.SaveChangesAsync(innerCt);
                return discount;
            }, ct);

            await PublishNotificationSafeAsync(rejected, ct);
            return await BuildResponseAsync(rejected, ct);
        }

        private async Task ApplyApprovalEffectsAsync(HeadDiscount discount, long actorUserId, CancellationToken ct)
        {
            if (discount.RecipientType == RecipientType.Agent)
            {
                var agent = await _db.FindAsync<Agent>(new object[] { discount.RecipientId }, ct);
                if (agent == null)
                    throw new KeyNotFoundException($"Agent #{discount.RecipientId} not found.");

                agent.CreditWallet(discount.Amount);
            }
            else
            {
                var creditPayload = new
                {
                    HeadId = discount.RecipientId,
                    Amount = discount.Amount,
                    Reason = $"Discount {discount.DocumentNumber}: {discount.Description}"
                };

                _db.Add(new OutboxMessage
                {
                    MessageType = "CreditHeadWallet",
                    AggregateType = "HeadDiscount",
                    AggregateId = discount.Id.ToString(),
                    Payload = JsonSerializer.Serialize(creditPayload),
                    Status = "pending",
                    CorrelationId = discount.CorrelationId,
                    AvailableAt = DateTime.UtcNow
                });
            }

            discount.Approve(actorUserId > 0 ? actorUserId : 1L);

            _db.Add(new AuditLog
            {
                ActorUserId = actorUserId > 0 ? actorUserId : 1L,
                Action = "head_discount.approved",
                EntityType = "HeadDiscount",
                EntityId = discount.Id.ToString(),
                NewState = JsonSerializer.Serialize(discount),
                CorrelationId = discount.CorrelationId
            });
        }

        private async Task<string> ResolveRecipientNameAsync(RecipientType recipientType, long recipientId, CancellationToken ct)
        {
            if (recipientType == RecipientType.Agent)
            {
                var agent = await _db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == recipientId, ct);
                if (agent == null)
                    throw new KeyNotFoundException($"Agent #{recipientId} not found.");

                var fullName = $"{agent.FirstName} {agent.LastName}".Trim();
                return string.IsNullOrWhiteSpace(fullName) ? $"Agent #{recipientId}" : fullName;
            }

            if (_salesPortalClient != null)
            {
                var head = await _salesPortalClient.GetHeadByIdAsync(recipientId, ct);
                if (head == null)
                    throw new KeyNotFoundException($"Customer head #{recipientId} not found.");

                var fullName = $"{head.FirstName} {head.LastName}".Trim();
                return string.IsNullOrWhiteSpace(fullName) ? $"Customer #{recipientId}" : fullName;
            }

            return $"Customer #{recipientId}";
        }

        private async Task PublishNotificationSafeAsync(HeadDiscount discount, CancellationToken ct)
        {
            try
            {
                var targets = new List<LedgerTarget>
                {
                    new(),
                    discount.RecipientType == RecipientType.Agent
                        ? new LedgerTarget(AgentId: discount.RecipientId)
                        : new LedgerTarget(HeadId: discount.RecipientId)
                };

                await _ledgerNotificationService.PublishLedgerChangedTargetsAsync(
                    referenceType: ReferenceTypes.Head,
                    referenceId: discount.Id.ToString(),
                    targets: targets,
                    cancellationToken: ct);
            }
            catch
            {
                // Notification delivery should not fail committed discount operations.
            }
        }

        private async Task<HeadDiscountResponse> BuildResponseAsync(HeadDiscount discount, CancellationToken ct)
        {
            var ids = new[] { discount.RequestedByUserId, discount.ApprovedByUserId ?? 0, discount.RejectedByUserId ?? 0 }
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            var names = ids.Any()
                ? await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct)
                : new Dictionary<long, string>();

            return MapToResponse(discount, names);
        }

        private static HeadDiscountResponse MapToResponse(HeadDiscount d, IReadOnlyDictionary<long, string> userNames)
        {
            string? ResolveUserName(long? id) =>
                id.HasValue && id.Value > 0 && userNames.TryGetValue(id.Value, out var name) ? name : null;

            return new HeadDiscountResponse(
                Id: d.Id,
                DocumentNumber: d.DocumentNumber,
                RecipientType: d.RecipientType.ToString().ToLowerInvariant(),
                RecipientId: d.RecipientId,
                RecipientName: d.RecipientName,
                Amount: d.Amount,
                Description: d.Description,
                Reference: d.Reference,
                Notes: d.Notes,
                Status: d.Status.ToString().ToLowerInvariant(),
                RequestedByUserId: d.RequestedByUserId,
                RequestedByName: ResolveUserName(d.RequestedByUserId),
                RequestedAt: d.RequestedAt,
                ApprovedByUserId: d.ApprovedByUserId,
                ApprovedByName: ResolveUserName(d.ApprovedByUserId),
                ApprovedAt: d.ApprovedAt,
                RejectedByUserId: d.RejectedByUserId,
                RejectedByName: ResolveUserName(d.RejectedByUserId),
                RejectedAt: d.RejectedAt,
                RejectionReason: d.RejectionReason,
                CorrelationId: d.CorrelationId,
                CreatedAt: d.CreatedAt,
                UpdatedAt: d.UpdatedAt,
                RowVersion: d.RowVersion != null && d.RowVersion.Length > 0 ? Convert.ToBase64String(d.RowVersion) : null
            );
        }

        private static RecipientType NormalizeRecipientType(string? raw)
        {
            var clean = (raw ?? string.Empty).Trim().ToLowerInvariant();
            return clean switch
            {
                "head" or "customer" => RecipientType.Head,
                "agent" or "agents" => RecipientType.Agent,
                _ => throw new ArgumentException("RecipientType must be 'head' (customer) or 'agent'.")
            };
        }
    }
}
