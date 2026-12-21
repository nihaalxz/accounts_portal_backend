using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.JournalEntries;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public sealed class JournalEntryService : IJournalEntryService
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, string> HeadNamesCache = new();

        private readonly IAccountsDbContext _db;
        private readonly IPartyTransferService _partyTransferService;
        private readonly IWalletTransferService _walletTransferService;
        private readonly IFinancialTransactionService _financialTransactionService;
        private readonly ISalesPortalClient _salesPortalClient;
        private readonly ITransactionalExecutor _transact;
        private readonly IIdempotencyRecoveryStore _idempotencyStore;
        private readonly IDocumentNumberGenerator _documentNumberGenerator;

        public JournalEntryService(
            IAccountsDbContext db,
            IPartyTransferService partyTransferService,
            IWalletTransferService walletTransferService,
            IFinancialTransactionService financialTransactionService,
            ISalesPortalClient salesPortalClient,
            ITransactionalExecutor transact,
            IIdempotencyRecoveryStore idempotencyStore,
            IDocumentNumberGenerator documentNumberGenerator)
        {
            _db = db;
            _partyTransferService = partyTransferService;
            _walletTransferService = walletTransferService;
            _financialTransactionService = financialTransactionService;
            _salesPortalClient = salesPortalClient;
            _transact = transact;
            _idempotencyStore = idempotencyStore;
            _documentNumberGenerator = documentNumberGenerator;
        }

        public async Task<JournalEntryResponse> CreateAsync(
            CreateJournalEntryRequest request,
            long actorUserId,
            CancellationToken cancellationToken)
        {
            // 1. Validate supported party types
            if (!Enum.TryParse<PartyType>(request.DebitPartyType, true, out var debitType) ||
                !Enum.TryParse<PartyType>(request.CreditPartyType, true, out var creditType))
            {
                throw new ArgumentException("Unsupported party type. Supported types: head, agent, supplier, bank, cash.");
            }

            // 2. Validate amount > 0.001
            if (request.Amount <= 0.001m)
                throw new ArgumentException("Amount must be greater than 0.001.");

            // 3. Prohibit self-transfers
            if (request.DebitPartyId == request.CreditPartyId &&
                string.Equals(request.DebitPartyType, request.CreditPartyType, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Self-transfers are not allowed.");
            }

            // 4. Validate combination, entry mode, & endpoints
            var entryMode = Journal.NormalizeEntryMode(request.EntryMode);
            if (!IsSupportedCombination(debitType, creditType))
                throw new InvalidOperationException($"Transfer combination '{request.DebitPartyType} -> {request.CreditPartyType}' is not supported.");

            if (entryMode != Journal.EntryModeTransfer && !IsCrossPerspectiveSupplierClientPair(debitType, creditType))
                throw new InvalidOperationException($"Entry mode '{entryMode}' is only supported for Supplier <-> Customer Head or Agent entries.");

            var normalizedDebitType = request.DebitPartyType.Trim().ToLowerInvariant();
            var normalizedCreditType = request.CreditPartyType.Trim().ToLowerInvariant();
            bool isDebitPartyDebitAction = entryMode != Journal.EntryModeDirectSettlement;

            await ValidateEndpointForCreateAsync(debitType, request.DebitPartyId, request.Amount, isDebit: isDebitPartyDebitAction, cancellationToken);
            await ValidateEndpointForCreateAsync(creditType, request.CreditPartyId, request.Amount, isDebit: entryMode == Journal.EntryModeDirectReversal, cancellationToken);

            // 5. Duplicate creations detection (same user + same debit + same credit + same amount + same note + same mode within last 2 mins)
            var timeLimit = DateTime.UtcNow.AddMinutes(-2);
            var expectedPendingRef = Journal.BuildTransferReference(journalNumber: null, entryMode);
            var isDuplicate = await _db.Journals.AnyAsync(j =>
                j.CreatedBy == actorUserId &&
                j.DebitPartyType == normalizedDebitType &&
                j.DebitPartyId == request.DebitPartyId &&
                j.CreditPartyType == normalizedCreditType &&
                j.CreditPartyId == request.CreditPartyId &&
                j.Amount == request.Amount &&
                j.Note == request.Note &&
                j.CreatedAt >= timeLimit &&
                (expectedPendingRef == null
                    ? (j.TransferReference == null || !j.TransferReference.Contains("MODE:"))
                    : (j.TransferReference != null && j.TransferReference.Contains(entryMode))),
                cancellationToken
            );

            if (isDuplicate)
                throw new InvalidOperationException("Duplicate journal entry detected. Please wait 2 minutes before submitting again.");

            // 6. Generate unique document number (TXSJRN000001)
            var journalNumber = await _documentNumberGenerator.GenerateDocumentNumberAsync("TXSJRN", "Seq_JournalEntryDocNo", cancellationToken);

            var journal = new Journal
            {
                JournalNumber = journalNumber,
                TransferReference = expectedPendingRef,
                DebitPartyType = normalizedDebitType,
                DebitPartyId = request.DebitPartyId,
                CreditPartyType = normalizedCreditType,
                CreditPartyId = request.CreditPartyId,
                Amount = request.Amount,
                Note = request.Note,
                Status = FinancialTransactionStatus.Pending,
                CreatedBy = actorUserId,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _db.Add(journal);
            await _db.SaveChangesAsync(cancellationToken);

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == actorUserId, cancellationToken);
            if (user != null && user.IsMasterAccountant())
            {
                return await ApproveAsync(journal.Id, actorUserId, Guid.NewGuid().ToString("N"), rowVersion: null, cancellationToken);
            }

            return await MapJournalToResponseAsync(journal, cancellationToken);
        }

        public async Task<JournalEntryResponse> ApproveAsync(
            long id,
            long actorUserId,
            string idempotencyKey,
            string? rowVersion,
            CancellationToken cancellationToken)
        {
            var idempotencyId = $"ApproveJournal:{idempotencyKey}";

            // 1. Idempotency Check
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                var existing = await _idempotencyStore.GetRecordAsync(idempotencyId, cancellationToken);
                if (existing != null)
                {
                    if (existing.Status == "completed")
                    {
                        var response = System.Text.Json.JsonSerializer.Deserialize<JournalEntryResponse>(existing.ResponseBody ?? "{}");
                        if (response != null) return response;
                    }
                    else
                    {
                        throw new InvalidOperationException("An approval request for this journal is already in progress.");
                    }
                }

                await _idempotencyStore.CreatePendingRecordAsync(
                    id: idempotencyId,
                    scope: "ApproveJournal",
                    key: idempotencyKey,
                    requestHash: "",
                    payload: "",
                    cancellationToken: cancellationToken
                );
            }

            JournalEntryResponse result;
            try
            {
                // 2. Load Journal
                var journal = await _db.Journals.FirstOrDefaultAsync(j => j.Id == id, cancellationToken);
                if (journal == null)
                    throw new KeyNotFoundException($"Journal with ID {id} not found.");

                // 3. Verify Status
                if (journal.Status != FinancialTransactionStatus.Pending)
                    throw new InvalidOperationException("Only pending journals can be approved.");

                // 4. Verify RowVersion
                if (!string.IsNullOrEmpty(rowVersion))
                {
                    var dbRowVersionStr = Convert.ToBase64String(journal.RowVersion);
                    if (dbRowVersionStr != rowVersion)
                    {
                        throw new DbUpdateConcurrencyException("The record has been modified by another accountant.");
                    }
                }

                if (!Enum.TryParse<PartyType>(journal.DebitPartyType, true, out var debitPartyType) ||
                    !Enum.TryParse<PartyType>(journal.CreditPartyType, true, out var creditPartyType))
                {
                    throw new InvalidOperationException($"Unsupported journal party types '{journal.DebitPartyType}' -> '{journal.CreditPartyType}'.");
                }

                var debitRef = new PartyReference(debitPartyType, journal.DebitPartyId);
                var creditRef = new PartyReference(creditPartyType, journal.CreditPartyId);
                var entryMode = journal.GetEntryMode();
                if (entryMode != Journal.EntryModeTransfer && !IsCrossPerspectiveSupplierClientPair(debitPartyType, creditPartyType))
                    throw new InvalidOperationException($"Entry mode '{entryMode}' is not valid for '{journal.DebitPartyType} -> {journal.CreditPartyType}'.");

                bool debitPartyCreditsWallet = entryMode == Journal.EntryModeDirectSettlement;
                bool creditPartyCreditsWallet = entryMode != Journal.EntryModeDirectReversal;

                var externalCompensations = new List<(PartyReference Party, bool WasCredit)>();

                try
                {
                    // 5. External operations outside SQL transaction (with deterministic idempotency keys)
                    if (debitRef.PartyType == PartyType.Head)
                    {
                        await ExecuteExternalHeadMoveAsync(debitRef, journal.Amount, journal.JournalNumber, isCredit: debitPartyCreditsWallet, id, cancellationToken);
                        externalCompensations.Add((debitRef, debitPartyCreditsWallet));
                    }

                    if (creditRef.PartyType == PartyType.Head)
                    {
                        await ExecuteExternalHeadMoveAsync(creditRef, journal.Amount, journal.JournalNumber, isCredit: creditPartyCreditsWallet, id, cancellationToken);
                        externalCompensations.Add((creditRef, creditPartyCreditsWallet));
                    }

                    // 6. SQL database updates committed atomically
                    result = await _transact.ExecuteInTransactionAsync(async (ct) =>
                    {
                        var innerJournal = await _db.Journals.FirstOrDefaultAsync(j => j.Id == id, ct);
                        if (innerJournal == null || innerJournal.Status != FinancialTransactionStatus.Pending)
                            throw new InvalidOperationException("Journal status changed during execution.");

                        // Concurrency RowVersion check inside transaction
                        if (!string.IsNullOrEmpty(rowVersion))
                        {
                            var innerRowVersionStr = Convert.ToBase64String(innerJournal.RowVersion);
                            if (innerRowVersionStr != rowVersion)
                            {
                                throw new DbUpdateConcurrencyException("The record has been modified by another user.");
                            }
                        }

                        // Local wallet updates
                        if (debitRef.PartyType != PartyType.Head)
                        {
                            if (debitPartyCreditsWallet)
                                await _walletTransferService.CreditAsync(debitRef, journal.Amount, journal.Note ?? "", ct);
                            else
                                await _walletTransferService.DebitAsync(debitRef, journal.Amount, journal.Note ?? "", ct);
                        }
                        if (creditRef.PartyType != PartyType.Head)
                        {
                            if (creditPartyCreditsWallet)
                                await _walletTransferService.CreditAsync(creditRef, journal.Amount, journal.Note ?? "", ct);
                            else
                                await _walletTransferService.DebitAsync(creditRef, journal.Amount, journal.Note ?? "", ct);
                        }

                        // Local transaction logging
                        await _financialTransactionService.CreateTransferTransactionsAsync(
                            journal.JournalNumber,
                            debitRef,
                            creditRef,
                            journal.Amount,
                            actorUserId,
                            entryMode,
                            journal.Note,
                            ct
                        );

                        // Update workflow status
                        innerJournal.Status = FinancialTransactionStatus.Approved;
                        innerJournal.ApprovedBy = actorUserId;
                        innerJournal.ApprovedAt = DateTime.UtcNow;
                        innerJournal.TransferReference = Journal.BuildTransferReference(journal.JournalNumber, entryMode);
                        innerJournal.UpdatedAt = DateTime.UtcNow;

                        // Create Audit Log
                        var auditLog = new AuditLog
                        {
                            ActorUserId = actorUserId,
                            Action = "ApprovePartyTransferJournal",
                            EntityType = "Journal",
                            EntityId = id.ToString(),
                            CorrelationId = Guid.NewGuid().ToString(),
                            OldState = $"Pending ({entryMode})",
                            NewState = $"Approved ({entryMode})",
                            Reason = $"Party transfer journal approved ({entryMode})"
                        };
                        _db.Add(auditLog);

                        await _db.SaveChangesAsync(ct);

                        return await MapJournalToResponseAsync(innerJournal, ct);
                    }, cancellationToken);
                }
                catch (Exception)
                {
                    // Compensation block for external wallet moves if SQL transaction failed
                    foreach (var (party, wasCredit) in externalCompensations)
                    {
                        try
                        {
                            if (wasCredit)
                            {
                                await _walletTransferService.DebitAsync(
                                    party,
                                    journal.Amount,
                                    $"Compensation for failed approval: {journal.JournalNumber}",
                                    $"journal:{id}:comp-debit:{party.PartyId}",
                                    cancellationToken);
                            }
                            else
                            {
                                await _walletTransferService.CreditAsync(
                                    party,
                                    journal.Amount,
                                    $"Compensation for failed approval: {journal.JournalNumber}",
                                    $"journal:{id}:comp-credit:{party.PartyId}",
                                    cancellationToken);
                            }
                        }
                        catch (Exception compEx)
                        {
                            Console.WriteLine($"[CRITICAL RECONCILIATION NEEDED] Compensation failed for Head ID {party.PartyId}: {compEx.Message}");
                        }
                    }

                    throw;
                }
            }
            catch (Exception)
            {
                if (!string.IsNullOrEmpty(idempotencyKey))
                {
                    await _idempotencyStore.RemovePendingRecordAsync(idempotencyId, cancellationToken);
                }
                throw;
            }

            // 7. Store Idempotency Result
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                var body = System.Text.Json.JsonSerializer.Serialize(result);
                await _idempotencyStore.CompleteRecordAsync(idempotencyId, 200, body, cancellationToken);
            }

            return result;
        }

        public async Task<JournalEntryResponse> RejectAsync(
            long id,
            long actorUserId,
            CancellationToken cancellationToken)
        {
            var journal = await _db.Journals.FirstOrDefaultAsync(j => j.Id == id, cancellationToken);
            if (journal == null)
                throw new KeyNotFoundException($"Journal with ID {id} not found.");

            if (journal.Status != FinancialTransactionStatus.Pending)
                throw new InvalidOperationException("Only pending journals can be rejected.");

            journal.Status = FinancialTransactionStatus.Rejected;
            journal.ApprovedBy = actorUserId; // Storing reject actor here
            journal.ApprovedAt = DateTime.UtcNow;
            journal.UpdatedAt = DateTime.UtcNow;

            var auditLog = new AuditLog
            {
                ActorUserId = actorUserId,
                Action = "RejectPartyTransferJournal",
                EntityType = "Journal",
                EntityId = id.ToString(),
                CorrelationId = Guid.NewGuid().ToString(),
                OldState = "Pending",
                NewState = "Rejected",
                Reason = "Party transfer journal rejected by accountant"
            };
            _db.Add(auditLog);

            await _db.SaveChangesAsync(cancellationToken);

            return await MapJournalToResponseAsync(journal, cancellationToken);
        }

        public async Task<JournalEntryResponse> GetByIdAsync(
            long id,
            CancellationToken cancellationToken)
        {
            var journal = await _db.Journals
                .AsNoTracking()
                .FirstOrDefaultAsync(j => j.Id == id, cancellationToken);
            if (journal == null)
                throw new KeyNotFoundException($"Journal with ID {id} not found.");

            return await MapJournalToResponseAsync(journal, cancellationToken);
        }

        public Task<List<JournalEntryResponse>> GetListAsync(CancellationToken cancellationToken)
            => GetListAsync(null, null, null, null, null, cancellationToken);

        public async Task<List<JournalEntryResponse>> GetListAsync(
            string? status,
            DateTime? startDate,
            DateTime? endDate,
            int? page,
            int? pageSize,
            CancellationToken cancellationToken)
        {
            var query = _db.Journals.AsNoTracking();
            var normalizedStatus = status?.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(normalizedStatus) && normalizedStatus != "all")
            {
                if (Enum.TryParse<FinancialTransactionStatus>(normalizedStatus, true, out var parsedStatus))
                {
                    query = query.Where(j => j.Status == parsedStatus);
                }
            }

            var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
            if (startUtc.HasValue)
            {
                query = normalizedStatus == "rejected"
                    ? query.Where(j => (j.ApprovedAt ?? j.UpdatedAt) >= startUtc.Value)
                    : normalizedStatus == "approved"
                        ? query.Where(j => (j.ApprovedAt ?? j.CreatedAt) >= startUtc.Value)
                        : query.Where(j => j.CreatedAt >= startUtc.Value);
            }

            if (endUtc.HasValue)
            {
                query = normalizedStatus == "rejected"
                    ? query.Where(j => (j.ApprovedAt ?? j.UpdatedAt) <= endUtc.Value)
                    : normalizedStatus == "approved"
                        ? query.Where(j => (j.ApprovedAt ?? j.CreatedAt) <= endUtc.Value)
                        : query.Where(j => j.CreatedAt <= endUtc.Value);
            }

            IQueryable<Journal> ordered = query.OrderByDescending(j => j.CreatedAt);
            if (page.HasValue || pageSize.HasValue)
            {
                var safePage = Math.Max(1, page ?? 1);
                var safePageSize = Math.Clamp(pageSize ?? 100, 1, 1000);
                ordered = ordered.Skip((safePage - 1) * safePageSize).Take(safePageSize);
            }

            var journals = await ordered.ToListAsync(cancellationToken);
            if (!journals.Any())
            {
                return new List<JournalEntryResponse>();
            }

            var agentIds = journals.Where(j => string.Equals(j.DebitPartyType, "agent", StringComparison.OrdinalIgnoreCase)).Select(j => j.DebitPartyId)
                .Concat(journals.Where(j => string.Equals(j.CreditPartyType, "agent", StringComparison.OrdinalIgnoreCase)).Select(j => j.CreditPartyId))
                .Distinct().ToList();
            var supplierIds = journals.Where(j => string.Equals(j.DebitPartyType, "supplier", StringComparison.OrdinalIgnoreCase)).Select(j => j.DebitPartyId)
                .Concat(journals.Where(j => string.Equals(j.CreditPartyType, "supplier", StringComparison.OrdinalIgnoreCase)).Select(j => j.CreditPartyId))
                .Distinct().ToList();
            var bankIds = journals.Where(j => string.Equals(j.DebitPartyType, "bank", StringComparison.OrdinalIgnoreCase)).Select(j => j.DebitPartyId)
                .Concat(journals.Where(j => string.Equals(j.CreditPartyType, "bank", StringComparison.OrdinalIgnoreCase)).Select(j => j.CreditPartyId))
                .Distinct().ToList();
            var cashIds = journals.Where(j => string.Equals(j.DebitPartyType, "cash", StringComparison.OrdinalIgnoreCase)).Select(j => j.DebitPartyId)
                .Concat(journals.Where(j => string.Equals(j.CreditPartyType, "cash", StringComparison.OrdinalIgnoreCase)).Select(j => j.CreditPartyId))
                .Distinct().ToList();
            var userIds = journals.Where(j => j.CreatedBy.HasValue).Select(j => j.CreatedBy!.Value)
                .Concat(journals.Where(j => j.ApprovedBy.HasValue).Select(j => j.ApprovedBy!.Value))
                .Distinct().ToList();

            var agents = agentIds.Any()
                ? await _db.Agents.AsNoTracking().Where(a => agentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.GetFullName(), cancellationToken)
                : new Dictionary<long, string>();
            var suppliers = supplierIds.Any()
                ? await _db.Suppliers.AsNoTracking().Where(s => supplierIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken)
                : new Dictionary<long, string>();
            var banks = bankIds.Any()
                ? await _db.Banks.AsNoTracking().Where(b => bankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => $"{b.BankName} ({b.AccountNumber})", cancellationToken)
                : new Dictionary<long, string>();
            var cashAccounts = cashIds.Any()
                ? await _db.Accounts.AsNoTracking().Where(a => cashIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, cancellationToken)
                : new Dictionary<long, string>();
            var users = userIds.Any()
                ? await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken)
                : new Dictionary<long, string>();

            var heads = new Dictionary<long, string>();

            // Collect only the head IDs actually referenced in these journals
            var referencedHeadIds = journals
                .Where(j => string.Equals(j.DebitPartyType, "head", StringComparison.OrdinalIgnoreCase))
                .Select(j => j.DebitPartyId)
                .Concat(journals
                    .Where(j => string.Equals(j.CreditPartyType, "head", StringComparison.OrdinalIgnoreCase))
                    .Select(j => j.CreditPartyId))
                .Distinct()
                .ToList();

            foreach (var hId in referencedHeadIds)
            {
                if (HeadNamesCache.TryGetValue(hId, out var cachedName))
                {
                    heads[hId] = cachedName;
                }
            }

            var missingHeadIds = referencedHeadIds.Where(id => !heads.ContainsKey(id)).ToList();
            if (missingHeadIds.Any())
            {
                using var batchHeadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                batchHeadCts.CancelAfter(TimeSpan.FromMilliseconds(2000));
                var headTasks = missingHeadIds.Select(async hId =>
                {
                    try
                    {
                        var head = await _salesPortalClient.GetHeadByIdAsync(hId, batchHeadCts.Token);
                        if (head != null)
                        {
                            var fullName = $"{head.FirstName} {head.LastName}".Trim();
                            return (hId, string.IsNullOrWhiteSpace(fullName) ? $"Head #{head.Id}" : fullName, true);
                        }
                    }
                    catch { }
                    return (hId, $"Head #{hId}", false);
                });

                var resolvedHeads = await Task.WhenAll(headTasks);
                foreach (var (hId, name, shouldCache) in resolvedHeads)
                {
                    if (shouldCache) HeadNamesCache[hId] = name;
                    heads[hId] = name;
                }
            }

            var responses = new List<JournalEntryResponse>();
            foreach (var j in journals)
            {
                string debitName = await ResolvePartyNameWithFallbackAsync(j.DebitPartyType, j.DebitPartyId, agents, suppliers, heads, banks, cashAccounts, cancellationToken);
                string creditName = await ResolvePartyNameWithFallbackAsync(j.CreditPartyType, j.CreditPartyId, agents, suppliers, heads, banks, cashAccounts, cancellationToken);

                users.TryGetValue(j.CreatedBy ?? 0, out var createdByName);
                users.TryGetValue(j.ApprovedBy ?? 0, out var approvedByName);

                responses.Add(new JournalEntryResponse(
                    Id: j.Id,
                    JournalNumber: j.JournalNumber,
                    TransferReference: j.GetCleanTransferReference(),
                    DebitPartyType: j.DebitPartyType,
                    DebitPartyId: j.DebitPartyId,
                    DebitPartyName: debitName,
                    CreditPartyType: j.CreditPartyType,
                    CreditPartyId: j.CreditPartyId,
                    CreditPartyName: creditName,
                    Amount: j.Amount,
                    Status: j.Status.ToString().ToLowerInvariant(),
                    Note: j.Note,
                    CreatedBy: j.CreatedBy,
                    CreatedByName: createdByName,
                    ApprovedBy: j.ApprovedBy,
                    ApprovedByName: approvedByName,
                    ApprovedAt: j.ApprovedAt,
                    CreatedAt: j.CreatedAt,
                    UpdatedAt: j.UpdatedAt,
                    RowVersion: Convert.ToBase64String(j.RowVersion),
                    EntryMode: j.GetEntryMode()
                ));
            }

            return responses;
        }

        private async Task<string> ResolvePartyNameWithFallbackAsync(
            string partyType, 
            long partyId, 
            Dictionary<long, string> agents, 
            Dictionary<long, string> suppliers, 
            Dictionary<long, string> heads,
            Dictionary<long, string> banks,
            Dictionary<long, string> cashAccounts,
            CancellationToken cancellationToken)
        {
            if (string.Equals(partyType, "agent", StringComparison.OrdinalIgnoreCase))
            {
                if (agents.TryGetValue(partyId, out var name)) return name;
                var resolved = await ResolvePartyNameAsync(partyType, partyId, cancellationToken);
                agents[partyId] = resolved;
                return resolved;
            }
            if (string.Equals(partyType, "supplier", StringComparison.OrdinalIgnoreCase))
            {
                if (suppliers.TryGetValue(partyId, out var name)) return name;
                var resolved = await ResolvePartyNameAsync(partyType, partyId, cancellationToken);
                suppliers[partyId] = resolved;
                return resolved;
            }
            if (string.Equals(partyType, "head", StringComparison.OrdinalIgnoreCase))
            {
                if (heads.TryGetValue(partyId, out var name)) return name;
                var resolved = await ResolvePartyNameAsync(partyType, partyId, cancellationToken);
                heads[partyId] = resolved;
                return resolved;
            }
            if (string.Equals(partyType, "bank", StringComparison.OrdinalIgnoreCase))
            {
                if (banks.TryGetValue(partyId, out var name)) return name;
                var resolved = await ResolvePartyNameAsync(partyType, partyId, cancellationToken);
                banks[partyId] = resolved;
                return resolved;
            }
            if (string.Equals(partyType, "cash", StringComparison.OrdinalIgnoreCase))
            {
                if (cashAccounts.TryGetValue(partyId, out var name)) return name;
                var resolved = await ResolvePartyNameAsync(partyType, partyId, cancellationToken);
                cashAccounts[partyId] = resolved;
                return resolved;
            }
            return "Unknown";
        }

        private async Task<string> ResolvePartyNameAsync(string partyType, long partyId, CancellationToken cancellationToken)
        {
            if (string.Equals(partyType, "agent", StringComparison.OrdinalIgnoreCase))
            {
                var agent = await _db.Agents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partyId, cancellationToken);
                return agent != null ? agent.GetFullName() : "Unknown Agent";
            }
            if (string.Equals(partyType, "supplier", StringComparison.OrdinalIgnoreCase))
            {
                var supplier = await _db.Suppliers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partyId, cancellationToken);
                return supplier != null ? supplier.Name : "Unknown Supplier";
            }
            if (string.Equals(partyType, "head", StringComparison.OrdinalIgnoreCase))
            {
                if (HeadNamesCache.TryGetValue(partyId, out var cachedName))
                {
                    return cachedName;
                }
                try
                {
                    var head = await _salesPortalClient.GetHeadByIdAsync(partyId, cancellationToken);
                    var resolvedName = head != null ? $"{head.FirstName} {head.LastName}".Trim() : $"Head #{partyId}";
                    if (string.IsNullOrWhiteSpace(resolvedName)) resolvedName = $"Head #{partyId}";
                    HeadNamesCache[partyId] = resolvedName;
                    return resolvedName;
                }
                catch
                {
                    return $"Head #{partyId}";
                }
            }
            if (string.Equals(partyType, "bank", StringComparison.OrdinalIgnoreCase))
            {
                var bank = await _db.Banks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partyId, cancellationToken);
                return bank != null ? $"{bank.BankName} ({bank.AccountNumber})" : $"Bank #{partyId}";
            }
            if (string.Equals(partyType, "cash", StringComparison.OrdinalIgnoreCase))
            {
                var account = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == partyId, cancellationToken);
                return account != null ? account.Name : $"Cash Account #{partyId}";
            }
            return "Unknown";
        }

        private async Task ExecuteExternalHeadMoveAsync(
            PartyReference headRef,
            decimal amount,
            string journalNumber,
            bool isCredit,
            long journalId,
            CancellationToken cancellationToken)
        {
            if (isCredit)
            {
                await _walletTransferService.CreditAsync(
                    headRef,
                    amount,
                    $"Journal Entry Credit: {journalNumber}",
                    $"journal:{journalId}:credit:{headRef.PartyId}",
                    cancellationToken);
            }
            else
            {
                await _walletTransferService.DebitAsync(
                    headRef,
                    amount,
                    $"Journal Entry Debit: {journalNumber}",
                    $"journal:{journalId}:debit:{headRef.PartyId}",
                    cancellationToken);
            }
        }

        private async Task ValidateEndpointForCreateAsync(PartyType partyType, long partyId, decimal amount, bool isDebit, CancellationToken cancellationToken)
        {
            if (partyType == PartyType.Supplier)
            {
                var exists = await _db.Suppliers.AsNoTracking().AnyAsync(s => s.Id == partyId && s.DeletedAt == null, cancellationToken);
                if (!exists)
                    throw new ArgumentException($"Supplier with ID {partyId} does not exist.");
            }
            else if (partyType == PartyType.Agent)
            {
                var exists = await _db.Agents.AsNoTracking().AnyAsync(a => a.Id == partyId, cancellationToken);
                if (!exists)
                    throw new ArgumentException($"Agent with ID {partyId} does not exist.");
            }
            else if (partyType == PartyType.Head)
            {
                var head = await _salesPortalClient.GetHeadByIdAsync(partyId, cancellationToken);
                if (head == null)
                    throw new ArgumentException($"Customer Head with ID {partyId} does not exist.");
            }
            else if (partyType == PartyType.Bank)
            {
                var bank = await _db.Banks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == partyId, cancellationToken);
                if (bank == null)
                    throw new ArgumentException($"Bank account with ID {partyId} does not exist.");
                if (!bank.IsActive)
                    throw new InvalidOperationException($"Bank account '{bank.BankName}' is inactive.");
                if (isDebit && bank.CurrentBalance < amount)
                    throw new InvalidOperationException($"Insufficient balance in source bank '{bank.BankName}'. Available: {bank.CurrentBalance:0.000}, Required: {amount:0.000}");
            }
            else if (partyType == PartyType.Cash)
            {
                var account = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == partyId, cancellationToken);
                if (account == null)
                    throw new ArgumentException($"Cash account with ID {partyId} does not exist.");
                if (!account.IsActive)
                    throw new InvalidOperationException($"Cash account '{account.Name}' is inactive.");
                if (account.Type != AccountType.Cash)
                    throw new InvalidOperationException($"Account '{account.Name}' is not a cash account.");
                if (isDebit && !account.HasSufficientBalance(amount))
                    throw new InvalidOperationException($"Insufficient balance in source cash account '{account.Name}'. Available: {account.CurrentBalance:0.000}, Required: {amount:0.000}");
            }
        }

        private async Task<JournalEntryResponse> MapJournalToResponseAsync(Journal j, CancellationToken ct)
        {
            var debitName = await ResolvePartyNameAsync(j.DebitPartyType, j.DebitPartyId, ct);
            var creditName = await ResolvePartyNameAsync(j.CreditPartyType, j.CreditPartyId, ct);

            string? createdByName = null;
            if (j.CreatedBy.HasValue)
            {
                var createdUser = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == j.CreatedBy.Value, ct);
                createdByName = createdUser?.Name;
            }

            string? approvedByName = null;
            if (j.ApprovedBy.HasValue)
            {
                var approvedUser = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == j.ApprovedBy.Value, ct);
                approvedByName = approvedUser?.Name;
            }

            return new JournalEntryResponse(
                Id: j.Id,
                JournalNumber: j.JournalNumber,
                TransferReference: j.GetCleanTransferReference(),
                DebitPartyType: j.DebitPartyType,
                DebitPartyId: j.DebitPartyId,
                DebitPartyName: debitName,
                CreditPartyType: j.CreditPartyType,
                CreditPartyId: j.CreditPartyId,
                CreditPartyName: creditName,
                Amount: j.Amount,
                Status: j.Status.ToString().ToLowerInvariant(),
                Note: j.Note,
                CreatedBy: j.CreatedBy,
                CreatedByName: createdByName,
                ApprovedBy: j.ApprovedBy,
                ApprovedByName: approvedByName,
                ApprovedAt: j.ApprovedAt,
                CreatedAt: j.CreatedAt,
                UpdatedAt: j.UpdatedAt,
                RowVersion: Convert.ToBase64String(j.RowVersion),
                EntryMode: j.GetEntryMode()
            );
        }

        private static bool IsCrossPerspectiveSupplierClientPair(PartyType a, PartyType b)
            => (a == PartyType.Supplier && (b == PartyType.Head || b == PartyType.Agent))
               || ((a == PartyType.Head || a == PartyType.Agent) && b == PartyType.Supplier);

        private static bool IsSupportedCombination(PartyType debit, PartyType credit)
        {
            return true;
        }
    }
}
