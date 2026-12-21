using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Payroll;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;
using TexasAccountsPortal.Domain.Services;

namespace TexasAccountsPortal.Infrastructure.Services
{
    public class PayrollService : IPayrollService
    {
        private readonly IAccountsDbContext _dbContext;
        private readonly ISalesPortalClient _salesPortalClient;
        private readonly IOperationalPortalClient _operationalPortalClient;
        private readonly IDocumentNumberGenerator? _documentNumberGenerator;

        public PayrollService(
            IAccountsDbContext dbContext,
            ISalesPortalClient salesPortalClient,
            IOperationalPortalClient operationalPortalClient,
            IDocumentNumberGenerator? documentNumberGenerator = null)
        {
            _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            _salesPortalClient = salesPortalClient ?? throw new ArgumentNullException(nameof(salesPortalClient));
            _operationalPortalClient = operationalPortalClient ?? throw new ArgumentNullException(nameof(operationalPortalClient));
            _documentNumberGenerator = documentNumberGenerator;
        }

        public async Task<IEnumerable<StaffUserLookupResponse>> GetAllStaffUsersAsync(CancellationToken ct = default)
        {
            var list = new List<StaffUserLookupResponse>();

            var localAccountsStaff = await _dbContext.Users
                .AsNoTracking()
                .Where(u => u.IsActive)
                .Select(u => new StaffUserLookupResponse("Account", u.Id, u.Name, u.Email, u.IsMasterAccountant() ? "Master Accountant" : "Accountant"))
                .ToListAsync(ct);
            list.AddRange(localAccountsStaff);

            try
            {
                var salesUsers = await _salesPortalClient.GetSalesUsersAsync(ct);
                if (salesUsers != null)
                {
                    list.AddRange(salesUsers.Select(u => new StaffUserLookupResponse("Sales", u.Id, u.Name, u.Email, "Sales Staff")));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GetAllStaffUsersAsync] Sales portal fetch failed: {ex.Message}");
            }

            try
            {
                var opUsers = await _operationalPortalClient.GetOperationalUsersAsync(ct);
                if (opUsers != null)
                {
                    list.AddRange(opUsers.Select(u => new StaffUserLookupResponse("Operational", u.Id, u.Name, u.Email, "Operational Staff")));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GetAllStaffUsersAsync] Operational portal fetch failed: {ex.Message}");
            }

            return list.GroupBy(x => $"{x.PortalType.ToLower()}_{x.PortalUserId}").Select(g => g.First());
        }

        public async Task<IEnumerable<SalaryProfileResponse>> GetSalaryProfilesAsync(string? portalType = null, string? status = null, CancellationToken ct = default)
        {
            var query = _dbContext.StaffSalaryProfiles.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(portalType))
            {
                query = query.Where(p => p.PortalType.ToLower() == portalType.ToLower());
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                query = query.Where(p => p.Status.ToLower() == status.ToLower());
            }

            var profiles = await query.OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
            if (!profiles.Any())
            {
                return Enumerable.Empty<SalaryProfileResponse>();
            }

            var keys = profiles.Select(p => (p.PortalType.ToLower(), p.PortalUserId));
            var staffLookup = await GetStaffUserLookupAsync(keys, ct);

            return profiles.Select(p =>
            {
                var key = (p.PortalType.ToLower(), p.PortalUserId);
                staffLookup.TryGetValue(key, out var staffUser);

                return new SalaryProfileResponse(
                    p.Id,
                    p.PortalType,
                    p.PortalUserId,
                    staffUser.name ?? p.EmployeeName,
                    staffUser.email ?? p.EmployeeEmail,
                    p.EmployeeCode,
                    p.BasicSalary,
                    p.DefaultMonthlyIncentive,
                    p.Currency,
                    p.EffectiveFrom,
                    p.EffectiveTo,
                    p.Status,
                    p.Remarks,
                    p.CreatedAt,
                    p.UpdatedAt,
                    p.Wallet,
                    p.Designation
                );
            });
        }

        public async Task<SalaryProfileResponse?> GetSalaryProfileByIdAsync(long id, CancellationToken ct = default)
        {
            var p = await _dbContext.StaffSalaryProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p == null) return null;

            var key = (p.PortalType.ToLower(), p.PortalUserId);
            var staffLookup = await GetStaffUserLookupAsync(new[] { key }, ct);
            staffLookup.TryGetValue(key, out var staffUser);

            return new SalaryProfileResponse(
                p.Id,
                p.PortalType,
                p.PortalUserId,
                staffUser.name ?? p.EmployeeName,
                staffUser.email ?? p.EmployeeEmail,
                p.EmployeeCode,
                p.BasicSalary,
                p.DefaultMonthlyIncentive,
                p.Currency,
                p.EffectiveFrom,
                p.EffectiveTo,
                p.Status,
                p.Remarks,
                p.CreatedAt,
                p.UpdatedAt,
                p.Wallet,
                p.Designation
            );
        }

        public async Task<SalaryProfileResponse> CreateSalaryProfileAsync(CreateSalaryProfileRequest request, CancellationToken ct = default)
        {
            var portalTypeRaw = string.IsNullOrWhiteSpace(request.PortalType) ? "Other" : request.PortalType.Trim();
            bool isOtherStaff = string.Equals(portalTypeRaw, "Other", StringComparison.OrdinalIgnoreCase);
            var portalTypeNormalized = isOtherStaff
                ? "Other"
                : string.Equals(portalTypeRaw, "Account", StringComparison.OrdinalIgnoreCase) ? "Account"
                : string.Equals(portalTypeRaw, "Sales", StringComparison.OrdinalIgnoreCase) ? "Sales"
                : string.Equals(portalTypeRaw, "Operational", StringComparison.OrdinalIgnoreCase) ? "Operational"
                : throw new InvalidOperationException("Invalid PortalType. Supported: 'Account', 'Sales', 'Operational', 'Other'.");

            string employeeName;
            string employeeEmail;
            long portalUserId;
            string employeeCode;

            if (isOtherStaff)
            {
                if (string.IsNullOrWhiteSpace(request.EmployeeName))
                {
                    throw new InvalidOperationException("Staff name is required for non-portal staff.");
                }

                employeeName = request.EmployeeName.Trim();
                employeeEmail = request.EmployeeEmail?.Trim() ?? string.Empty;
                portalUserId = 0L;

                var existingOther = await _dbContext.StaffSalaryProfiles
                    .FirstOrDefaultAsync(p =>
                        p.PortalType.ToLower() == "other" &&
                        p.Status == "Active" &&
                        p.EmployeeName.ToLower() == employeeName.ToLower(), ct);
                if (existingOther != null)
                {
                    throw new InvalidOperationException($"An active salary profile already exists for non-portal staff '{employeeName}'.");
                }

                employeeCode = string.IsNullOrWhiteSpace(request.EmployeeCode)
                    ? $"OTH-{DateTime.UtcNow:yyMMddHHmmss}"
                    : request.EmployeeCode.Trim();
            }
            else
            {
                if (request.PortalUserId <= 0)
                {
                    throw new InvalidOperationException("Please select a valid staff member.");
                }

                var existing = await _dbContext.StaffSalaryProfiles
                    .FirstOrDefaultAsync(p => p.PortalType.ToLower() == portalTypeNormalized.ToLower() && p.PortalUserId == request.PortalUserId, ct);

                if (existing != null)
                {
                    throw new InvalidOperationException($"Salary profile already exists for {portalTypeNormalized} user #{request.PortalUserId}.");
                }

                var staffLookup = await GetStaffUserLookupAsync(new[] { (portalTypeNormalized.ToLower(), request.PortalUserId) }, ct);
                staffLookup.TryGetValue((portalTypeNormalized.ToLower(), request.PortalUserId), out var staffUser);

                portalUserId = request.PortalUserId;
                employeeName = !string.IsNullOrWhiteSpace(staffUser.name)
                    ? staffUser.name!
                    : (!string.IsNullOrWhiteSpace(request.EmployeeName) ? request.EmployeeName.Trim() : $"Staff #{request.PortalUserId}");
                employeeEmail = staffUser.email ?? request.EmployeeEmail?.Trim() ?? string.Empty;
                employeeCode = string.IsNullOrWhiteSpace(request.EmployeeCode)
                    ? $"{portalTypeNormalized.ToUpper()[..3]}-{request.PortalUserId}"
                    : request.EmployeeCode.Trim();
            }

            var profile = new StaffSalaryProfile
            {
                PortalType = portalTypeNormalized,
                PortalUserId = portalUserId,
                EmployeeName = employeeName,
                EmployeeEmail = employeeEmail,
                EmployeeCode = employeeCode,
                Designation = string.IsNullOrWhiteSpace(request.Designation) ? null : request.Designation.Trim(),
                BasicSalary = request.BasicSalary,
                DefaultMonthlyIncentive = request.DefaultMonthlyIncentive,
                Currency = "BHD",
                EffectiveFrom = request.EffectiveFrom == default ? DateTime.UtcNow : request.EffectiveFrom,
                Status = "Active",
                Remarks = request.Remarks,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _dbContext.Add(profile);
            await _dbContext.SaveChangesAsync(ct);

            if (isOtherStaff && string.IsNullOrWhiteSpace(request.EmployeeCode))
            {
                profile.EmployeeCode = $"OTH-{profile.Id}";
                await _dbContext.SaveChangesAsync(ct);
            }

            if (request.OpeningBalance.HasValue && request.OpeningBalance.Value != 0m)
            {
                StaffSalaryWalletHelper.ApplySignedWalletEntry(
                    _dbContext,
                    profile,
                    StaffWalletTransactionTypes.OpeningBalance,
                    request.OpeningBalance.Value,
                    "Opening balance carried forward from previous period",
                    1L,
                    remarks: request.Remarks);
                await _dbContext.SaveChangesAsync(ct);
            }

            return (await GetSalaryProfileByIdAsync(profile.Id, ct))!;
        }

        public async Task<SalaryProfileResponse> UpdateSalaryProfileAsync(long id, UpdateSalaryProfileRequest request, long changedByUserId, CancellationToken ct = default)
        {
            var profile = await _dbContext.StaffSalaryProfiles.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (profile == null)
            {
                throw new KeyNotFoundException($"Salary profile #{id} not found.");
            }

            var revision = new SalaryRevision
            {
                SalaryProfileId = profile.Id,
                OldBasicSalary = profile.BasicSalary,
                NewBasicSalary = request.NewBasicSalary,
                OldMonthlyIncentive = profile.DefaultMonthlyIncentive,
                NewMonthlyIncentive = request.NewMonthlyIncentive,
                Reason = request.Reason ?? string.Empty,
                EffectiveDate = request.EffectiveDate == default ? DateTime.UtcNow : request.EffectiveDate,
                ChangedBy = changedByUserId,
                CreatedAt = DateTime.UtcNow
            };

            profile.BasicSalary = request.NewBasicSalary;
            profile.DefaultMonthlyIncentive = request.NewMonthlyIncentive;
            if (!string.IsNullOrWhiteSpace(request.Remarks)) profile.Remarks = request.Remarks;
            profile.UpdatedAt = DateTime.UtcNow;

            _dbContext.Add(revision);
            await _dbContext.SaveChangesAsync(ct);

            return (await GetSalaryProfileByIdAsync(profile.Id, ct))!;
        }

        public async Task<SalaryProfileResponse> UpdateSalaryProfileStatusAsync(long id, UpdateSalaryProfileStatusRequest request, long actionUserId, CancellationToken ct = default)
        {
            var profile = await _dbContext.StaffSalaryProfiles.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (profile == null)
            {
                throw new KeyNotFoundException($"Salary profile #{id} not found.");
            }

            var rawStatus = request.Status?.Trim();
            string normalizedStatus;
            if (string.Equals(rawStatus, "Inactive", StringComparison.OrdinalIgnoreCase))
            {
                normalizedStatus = "Inactive";
                profile.EffectiveTo = DateTime.UtcNow;
            }
            else if (string.Equals(rawStatus, "Active", StringComparison.OrdinalIgnoreCase))
            {
                normalizedStatus = "Active";
                profile.EffectiveTo = null;
            }
            else
            {
                throw new InvalidOperationException("Invalid status. Supported values: 'Active', 'Inactive'.");
            }

            profile.Status = normalizedStatus;
            if (!string.IsNullOrWhiteSpace(request.Remarks))
            {
                profile.Remarks = request.Remarks.Trim();
            }
            profile.UpdatedAt = DateTime.UtcNow;

            await _dbContext.SaveChangesAsync(ct);

            return (await GetSalaryProfileByIdAsync(profile.Id, ct))!;
        }

        public async Task<IEnumerable<SalaryRevisionResponse>> GetSalaryRevisionsAsync(long salaryProfileId, CancellationToken ct = default)
        {
            var revisions = await _dbContext.SalaryRevisions
                .AsNoTracking()
                .Where(r => r.SalaryProfileId == salaryProfileId)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync(ct);

            return revisions.Select(r => new SalaryRevisionResponse(
                r.Id,
                r.SalaryProfileId,
                r.OldBasicSalary,
                r.NewBasicSalary,
                r.OldMonthlyIncentive,
                r.NewMonthlyIncentive,
                r.Reason,
                r.EffectiveDate,
                r.ChangedBy,
                r.CreatedAt
            ));
        }

        public Task<IEnumerable<SalaryPaymentResponse>> GetSalaryPaymentsAsync(string? status = null, int? month = null, int? year = null, string? portalType = null, CancellationToken ct = default)
            => GetSalaryPaymentsAsync(status, month, year, portalType, null, null, null, null, ct);

        public async Task<IEnumerable<SalaryPaymentResponse>> GetSalaryPaymentsAsync(
            string? status,
            int? month,
            int? year,
            string? portalType,
            DateTime? startDate,
            DateTime? endDate,
            int? page,
            int? pageSize,
            CancellationToken ct = default)
        {
            var query = _dbContext.SalaryPayments
                .Include(p => p.SalaryProfile)
                .Include(p => p.CashAccount)
                .Include(p => p.BankAccount)
                .AsNoTracking()
                .AsQueryable();

            var normalizedStatuses = string.IsNullOrWhiteSpace(status) || status.Trim().Equals("all", StringComparison.OrdinalIgnoreCase)
                ? Array.Empty<string>()
                : status.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => s.ToLowerInvariant())
                    .ToArray();

            if (normalizedStatuses.Length == 1)
            {
                var singleStatus = normalizedStatuses[0];
                query = query.Where(p => p.Status.ToLower() == singleStatus);
            }
            else if (normalizedStatuses.Length > 1)
            {
                query = query.Where(p => normalizedStatuses.Contains(p.Status.ToLower()));
            }

            if (month.HasValue)
            {
                query = query.Where(p => p.PayrollMonth == month.Value);
            }

            if (year.HasValue)
            {
                query = query.Where(p => p.PayrollYear == year.Value);
            }

            if (!string.IsNullOrWhiteSpace(portalType))
            {
                query = query.Where(p => p.SalaryProfile != null && p.SalaryProfile.PortalType.ToLower() == portalType.ToLower());
            }

            var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
            var useUpdatedDate = normalizedStatuses.Contains("paid") || normalizedStatuses.Contains("cancelled");
            if (startUtc.HasValue)
            {
                query = useUpdatedDate
                    ? query.Where(p => (p.UpdatedAt ?? p.PaymentDate) >= startUtc.Value)
                    : query.Where(p => p.PaymentDate >= startUtc.Value);
            }

            if (endUtc.HasValue)
            {
                query = useUpdatedDate
                    ? query.Where(p => (p.UpdatedAt ?? p.PaymentDate) <= endUtc.Value)
                    : query.Where(p => p.PaymentDate <= endUtc.Value);
            }

            IQueryable<SalaryPayment> ordered = query.OrderByDescending(p => p.CreatedAt);
            if (page.HasValue || pageSize.HasValue)
            {
                var safePage = Math.Max(1, page ?? 1);
                var safePageSize = Math.Clamp(pageSize ?? 100, 1, 1000);
                ordered = ordered.Skip((safePage - 1) * safePageSize).Take(safePageSize);
            }

            var payments = await ordered.ToListAsync(ct);
            if (!payments.Any())
            {
                return Enumerable.Empty<SalaryPaymentResponse>();
            }

            var keys = payments.Select(p => (p.SalaryProfile?.PortalType.ToLower() ?? "account", p.SalaryProfile?.PortalUserId ?? 0));
            var staffUsers = await GetStaffUserLookupAsync(keys, ct);

            return payments.Select(p =>
            {
                var portalTypeStr = p.SalaryProfile?.PortalType ?? "Account";
                var portalUserId = p.SalaryProfile?.PortalUserId ?? 0;
                var key = (portalTypeStr.ToLower(), portalUserId);
                staffUsers.TryGetValue(key, out var user);

                return new SalaryPaymentResponse(
                    p.Id,
                    p.SalaryProfileId,
                    portalTypeStr,
                    portalUserId,
                    user.name ?? (string.IsNullOrWhiteSpace(p.SalaryProfile?.EmployeeName) ? $"Staff #{portalUserId}" : p.SalaryProfile!.EmployeeName),
                    p.SalaryProfile?.EmployeeCode ?? string.Empty,
                    p.PayrollMonth,
                    p.PayrollYear,
                    p.BasicSalary,
                    p.Incentive,
                    p.Bonus,
                    p.Allowance,
                    p.Deduction,
                    p.NetSalary,
                    p.PaymentMethod,
                    p.CashAccountId,
                    p.CashAccount?.Name,
                    p.BankAccountId,
                    p.BankAccount?.BankName,
                    p.TransactionReference,
                    p.PaymentDate,
                    p.PaidByUserId,
                    p.Status,
                    p.Remarks,
                    p.CreatedAt,
                    p.UpdatedAt,
                    p.PayoutType
                );
            });
        }

        public async Task<SalaryPaymentResponse?> GetSalaryPaymentByIdAsync(long id, CancellationToken ct = default)
        {
            var p = await _dbContext.SalaryPayments
                .Include(x => x.SalaryProfile)
                .Include(x => x.CashAccount)
                .Include(x => x.BankAccount)
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id, ct);

            if (p == null) return null;

            var portalTypeStr = p.SalaryProfile?.PortalType ?? "Account";
            var portalUserId = p.SalaryProfile?.PortalUserId ?? 0;
            var key = (portalTypeStr.ToLower(), portalUserId);
            var staffLookup = await GetStaffUserLookupAsync(new[] { key }, ct);
            staffLookup.TryGetValue(key, out var user);

            return new SalaryPaymentResponse(
                p.Id,
                p.SalaryProfileId,
                portalTypeStr,
                portalUserId,
                user.name ?? (string.IsNullOrWhiteSpace(p.SalaryProfile?.EmployeeName) ? $"Staff #{portalUserId}" : p.SalaryProfile!.EmployeeName),
                p.SalaryProfile?.EmployeeCode ?? string.Empty,
                p.PayrollMonth,
                p.PayrollYear,
                p.BasicSalary,
                p.Incentive,
                p.Bonus,
                p.Allowance,
                p.Deduction,
                p.NetSalary,
                p.PaymentMethod,
                p.CashAccountId,
                p.CashAccount?.Name,
                p.BankAccountId,
                p.BankAccount?.BankName,
                p.TransactionReference,
                p.PaymentDate,
                p.PaidByUserId,
                p.Status,
                p.Remarks,
                p.CreatedAt,
                p.UpdatedAt,
                p.PayoutType
            );
        }

        private async Task<(string PaymentMethod, long? CashAccountId, long? BankAccountId)> ResolvePaymentSourceAsync(
            string? rawMethod,
            long? rawCashAccountId,
            long? rawBankAccountId,
            CancellationToken ct)
        {
            var methodNormalized = rawMethod?.Trim();
            if (string.Equals(methodNormalized, "Cash Account", StringComparison.OrdinalIgnoreCase))
            {
                if (!rawCashAccountId.HasValue || rawCashAccountId.Value <= 0)
                {
                    throw new InvalidOperationException("CashAccountId is required for Cash Account payment method.");
                }
                var cashExists = await _dbContext.Accounts.AnyAsync(a => a.Id == rawCashAccountId.Value && a.DeletedAt == null && a.IsActive, ct);
                if (!cashExists)
                {
                    throw new KeyNotFoundException($"Cash Account #{rawCashAccountId.Value} not found or inactive.");
                }
                return ("Cash Account", rawCashAccountId.Value, null);
            }

            if (string.Equals(methodNormalized, "Bank Account", StringComparison.OrdinalIgnoreCase))
            {
                if (!rawBankAccountId.HasValue || rawBankAccountId.Value <= 0)
                {
                    throw new InvalidOperationException("BankAccountId is required for Bank Account payment method.");
                }
                var bankExists = await _dbContext.Banks.AnyAsync(b => b.Id == rawBankAccountId.Value && b.DeletedAt == null && b.IsActive, ct);
                if (!bankExists)
                {
                    throw new KeyNotFoundException($"Bank Account #{rawBankAccountId.Value} not found or inactive.");
                }
                return ("Bank Account", null, rawBankAccountId.Value);
            }

            throw new InvalidOperationException("Invalid payment method. Supported: 'Cash Account', 'Bank Account'.");
        }

        public async Task<SalaryPaymentResponse> CreateSalaryPaymentAsync(CreateSalaryPaymentRequest request, long paidByUserId, CancellationToken ct = default)
        {
            var profile = await _dbContext.StaffSalaryProfiles.FirstOrDefaultAsync(p => p.Id == request.SalaryProfileId, ct);
            if (profile == null)
            {
                throw new KeyNotFoundException($"Salary profile #{request.SalaryProfileId} not found.");
            }

            var methodNormalized = request.PaymentMethod?.Trim();
            bool hasNoMethod = string.IsNullOrWhiteSpace(methodNormalized)
                || string.Equals(methodNormalized, "Unassigned", StringComparison.OrdinalIgnoreCase);
            bool hasNoAccount = !request.CashAccountId.HasValue && !request.BankAccountId.HasValue;

            string resolvedMethod;
            long? cashAccountId = null;
            long? bankAccountId = null;
            string status;

            if (hasNoMethod && hasNoAccount)
            {
                // Stage 1 (HR submission): amount & date set, awaiting Normal Accountant to assign Cash/Bank account.
                resolvedMethod = "Unassigned";
                status = "PendingAccount";
            }
            else
            {
                (resolvedMethod, cashAccountId, bankAccountId) = await ResolvePaymentSourceAsync(
                    request.PaymentMethod,
                    request.CashAccountId,
                    request.BankAccountId,
                    ct);

                var postingUser = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == paidByUserId, ct);
                bool isMasterAccountant = postingUser != null && postingUser.IsMasterAccountant();
                status = isMasterAccountant ? "Paid" : "Pending";
            }

            decimal netSalary = request.BasicSalary + request.Incentive + request.Bonus + request.Allowance - request.Deduction;
            if (netSalary <= 0m)
            {
                throw new InvalidOperationException("Payout net amount must be greater than zero.");
            }

            var payoutType = NormalizePayoutType(request.PayoutType);

            var payment = new SalaryPayment
            {
                SalaryProfileId = request.SalaryProfileId,
                PayrollMonth = request.PayrollMonth,
                PayrollYear = request.PayrollYear,
                BasicSalary = request.BasicSalary,
                Incentive = request.Incentive,
                Bonus = request.Bonus,
                Allowance = request.Allowance,
                Deduction = request.Deduction,
                NetSalary = netSalary,
                PaymentMethod = resolvedMethod,
                CashAccountId = cashAccountId,
                BankAccountId = bankAccountId,
                TransactionReference = request.TransactionReference ?? string.Empty,
                PayoutType = payoutType,
                PaymentDate = request.PaymentDate == default ? DateTime.UtcNow : request.PaymentDate,
                PaidByUserId = paidByUserId,
                Status = status,
                Remarks = request.Remarks,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _dbContext.Add(payment);
            await _dbContext.SaveChangesAsync(ct);

            if (string.Equals(status, "Paid", StringComparison.OrdinalIgnoreCase))
            {
                await ExecuteAccountPayoutAsync(payment, ct);
                await _dbContext.SaveChangesAsync(ct);
            }
            else if (string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                await CreatePendingSalaryExpenseAsync(payment, ct);
                await _dbContext.SaveChangesAsync(ct);
            }

            return (await GetSalaryPaymentByIdAsync(payment.Id, ct))!;
        }

        public async Task<SalaryPaymentResponse> AssignSalaryPaymentAccountAsync(long id, AssignSalaryPaymentAccountRequest request, long actionUserId, CancellationToken ct = default)
        {
            var payment = await _dbContext.SalaryPayments.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (payment == null)
            {
                throw new KeyNotFoundException($"Salary payment #{id} not found.");
            }

            if (string.Equals(payment.Status, "Paid", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Paid payroll is immutable and cannot be modified.");
            }

            if (string.Equals(payment.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Cancelled payroll cannot have an account assigned.");
            }

            var (resolvedMethod, cashAccountId, bankAccountId) = await ResolvePaymentSourceAsync(
                request.PaymentMethod,
                request.CashAccountId,
                request.BankAccountId,
                ct);

            payment.PaymentMethod = resolvedMethod;
            payment.CashAccountId = cashAccountId;
            payment.BankAccountId = bankAccountId;
            if (!string.IsNullOrWhiteSpace(request.TransactionReference))
            {
                payment.TransactionReference = request.TransactionReference.Trim();
            }
            if (!string.IsNullOrWhiteSpace(request.Remarks))
            {
                payment.Remarks = request.Remarks.Trim();
            }

            // Stage 2: Always remains in Pending state for Master Accountant final approval.
            payment.Status = "Pending";
            payment.UpdatedAt = DateTime.UtcNow;

            var correlationId = $"SalaryPayout_{payment.Id}";
            var existingExpense = await _dbContext.Expenses.FirstOrDefaultAsync(e => e.CorrelationId == correlationId, ct);
            if (existingExpense != null)
            {
                if (existingExpense.Status == ExpenseStatus.Draft || existingExpense.Status == ExpenseStatus.PendingApproval)
                {
                    PaymentMethod payMethod = cashAccountId.HasValue ? PaymentMethod.Cash : PaymentMethod.Bank;
                    existingExpense.UpdatePaymentSource(payMethod, cashAccountId, bankAccountId, payment.Remarks);
                }
            }
            else
            {
                if (actionUserId > 0 && payment.PaidByUserId <= 0)
                {
                    payment.PaidByUserId = actionUserId;
                }
                await CreatePendingSalaryExpenseAsync(payment, ct);
            }

            await _dbContext.SaveChangesAsync(ct);

            return (await GetSalaryPaymentByIdAsync(payment.Id, ct))!;
        }

        public async Task<SalaryPaymentResponse> UpdateSalaryPaymentStatusAsync(long id, UpdateSalaryPaymentStatusRequest request, long actionUserId, CancellationToken ct = default)
        {
            var payment = await _dbContext.SalaryPayments.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (payment == null)
            {
                throw new KeyNotFoundException($"Salary payment #{id} not found.");
            }

            if (string.Equals(payment.Status, "Paid", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Paid payroll is immutable and cannot be edited or changed.");
            }

            var targetStatus = request.Status?.Trim();
            if (string.Equals(targetStatus, "Paid", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(payment.Status, "PendingAccount", StringComparison.OrdinalIgnoreCase)
                    || (!payment.CashAccountId.HasValue && !payment.BankAccountId.HasValue))
                {
                    throw new InvalidOperationException("Cannot approve salary payout before a Cash Account or Bank Account is assigned.");
                }

                if (!string.Equals(payment.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Only payouts in 'Pending' state can be approved (current status: '{payment.Status}').");
                }

                payment.PaidByUserId = actionUserId;
                await ExecuteAccountPayoutAsync(payment, ct);
                payment.Status = "Paid";
            }
            else if (string.Equals(targetStatus, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                payment.Status = "Cancelled";
                var correlationId = $"SalaryPayout_{payment.Id}";
                var existingExpense = await _dbContext.Expenses.FirstOrDefaultAsync(e => e.CorrelationId == correlationId, ct);
                if (existingExpense != null && existingExpense.Status == ExpenseStatus.PendingApproval)
                {
                    existingExpense.Reject(actionUserId, request.Remarks ?? "Cancelled by Master Accountant");
                }
            }
            else
            {
                throw new InvalidOperationException("Only 'Paid' or 'Cancelled' status transitions are allowed.");
            }

            if (!string.IsNullOrWhiteSpace(request.Remarks))
            {
                payment.Remarks = request.Remarks;
            }
            payment.UpdatedAt = DateTime.UtcNow;

            await _dbContext.SaveChangesAsync(ct);

            return (await GetSalaryPaymentByIdAsync(payment.Id, ct))!;
        }

        private async Task CreatePendingSalaryExpenseAsync(SalaryPayment payment, CancellationToken ct)
        {
            var correlationId = $"SalaryPayout_{payment.Id}";
            var existingExpense = await _dbContext.Expenses.FirstOrDefaultAsync(e => e.CorrelationId == correlationId, ct);
            if (existingExpense != null) return;

            PaymentMethod payMethod = payment.CashAccountId.HasValue ? PaymentMethod.Cash : PaymentMethod.Bank;

            if (payment.SalaryProfile == null)
            {
                payment.SalaryProfile = await _dbContext.StaffSalaryProfiles.FirstOrDefaultAsync(p => p.Id == payment.SalaryProfileId, ct);
            }

            string staffInfo = await BuildStaffInfoAsync(payment.SalaryProfile, ct);

            var remarksStr = string.IsNullOrWhiteSpace(payment.Remarks) ? string.Empty : $" - {payment.Remarks}";
            var description = $"Salary Payout{staffInfo} for {payment.PayrollMonth:D2}/{payment.PayrollYear}{remarksStr}";
            var actionUser = payment.PaidByUserId > 0 ? payment.PaidByUserId : 1;

            var salaryHeader = await _dbContext.ExpenseHeaders
                .FirstOrDefaultAsync(h => h.Name == "Staff Salary", ct);
            if (salaryHeader == null)
            {
                salaryHeader = new ExpenseHeader
                {
                    Name = "Staff Salary",
                    Category = "Expenses",
                    Description = "Operational staff salary and payroll payouts",
                    CreatedBy = actionUser,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                _dbContext.Add(salaryHeader);
                await _dbContext.SaveChangesAsync(ct);
            }

            string expenseNumber = await ExpenseDocumentNumberHelper.GenerateUniqueExpenseNumberAsync(
                _dbContext,
                _documentNumberGenerator,
                ct);

            var expenseRecord = Expense.Create(
                expenseNumber: expenseNumber,
                expenseCategoryId: salaryHeader.Id,
                amount: payment.NetSalary,
                description: description,
                paymentMethod: payMethod,
                expenseDate: payment.PaymentDate,
                correlationId: correlationId,
                createdBy: actionUser,
                currency: "BHD",
                sourceAccountId: payment.CashAccountId,
                sourceBankId: payment.BankAccountId,
                notes: payment.Remarks
            );

            expenseRecord.Submit();
            _dbContext.Add(expenseRecord);
        }

        private async Task ExecuteAccountPayoutAsync(SalaryPayment payment, CancellationToken ct)
        {
            if (!payment.CashAccountId.HasValue && !payment.BankAccountId.HasValue)
            {
                throw new InvalidOperationException("Cannot disburse salary payout without an assigned Cash Account or Bank Account.");
            }

            decimal? balanceAfter = null;
            long? sourceAccountId = null;
            long? sourceBankId = null;
            PaymentMethod payMethod = PaymentMethod.Cash;

            if (payment.CashAccountId.HasValue)
            {
                var cashAccount = await _dbContext.Accounts.FirstOrDefaultAsync(a => a.Id == payment.CashAccountId.Value, ct);
                if (cashAccount == null)
                {
                    throw new KeyNotFoundException($"Cash Account #{payment.CashAccountId.Value} not found.");
                }
                cashAccount.Debit(payment.NetSalary);
                balanceAfter = cashAccount.CurrentBalance;
                sourceAccountId = cashAccount.Id;
                payMethod = PaymentMethod.Cash;
            }
            else if (payment.BankAccountId.HasValue)
            {
                var bankAccount = await _dbContext.Banks.FirstOrDefaultAsync(b => b.Id == payment.BankAccountId.Value, ct);
                if (bankAccount == null)
                {
                    throw new KeyNotFoundException($"Bank Account #{payment.BankAccountId.Value} not found.");
                }
                bankAccount.Debit(payment.NetSalary);
                balanceAfter = bankAccount.CurrentBalance;
                sourceBankId = bankAccount.Id;
                payMethod = PaymentMethod.Bank;
            }

            if (payment.SalaryProfile == null)
            {
                payment.SalaryProfile = await _dbContext.StaffSalaryProfiles.FirstOrDefaultAsync(p => p.Id == payment.SalaryProfileId, ct);
            }

            string staffInfo = await BuildStaffInfoAsync(payment.SalaryProfile, ct);

            var remarksStr = string.IsNullOrWhiteSpace(payment.Remarks) ? string.Empty : $" - {payment.Remarks}";
            var description = $"Salary Payout{staffInfo} for {payment.PayrollMonth:D2}/{payment.PayrollYear}{remarksStr}";
            var refId = payment.Id > 0 ? payment.Id.ToString() : (!string.IsNullOrWhiteSpace(payment.TransactionReference) ? payment.TransactionReference : null);
            var actionUser = payment.PaidByUserId > 0 ? payment.PaidByUserId : 1;

            var financialTxn = FinancialTransaction.Create(
                transactionType: FinancialTransactionType.Outgoing,
                amount: payment.NetSalary,
                paymentMethod: payMethod,
                createdBy: actionUser,
                sourceAccountId: sourceAccountId,
                sourceBankId: sourceBankId,
                referenceType: TransactionReferenceType.Salary,
                referenceId: refId,
                description: description,
                initialStatus: FinancialTransactionStatus.Pending
            );

            financialTxn.BalanceAfter = balanceAfter;
            financialTxn.Approve(actionUser);

            _dbContext.Add(financialTxn);
            await _dbContext.SaveChangesAsync(ct);

            await StaffSalaryWalletHelper.ApplyPaidSalaryPaymentToWalletAsync(
                _dbContext,
                payment,
                financialTxn.Id,
                actionUser,
                ct);

            var correlationId = $"SalaryPayout_{payment.Id}";
            var existingExpense = await _dbContext.Expenses.FirstOrDefaultAsync(e => e.CorrelationId == correlationId, ct);

            if (existingExpense != null)
            {
                existingExpense.Approve(actionUser, financialTxn.Id);
                return;
            }

            var salaryHeader = await _dbContext.ExpenseHeaders
                .FirstOrDefaultAsync(h => h.Name == "Staff Salary", ct);
            if (salaryHeader == null)
            {
                salaryHeader = new ExpenseHeader
                {
                    Name = "Staff Salary",
                    Category = "Expenses",
                    Description = "Operational staff salary and payroll payouts",
                    CreatedBy = actionUser,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                _dbContext.Add(salaryHeader);
                await _dbContext.SaveChangesAsync(ct);
            }

            string expenseNumber = await ExpenseDocumentNumberHelper.GenerateUniqueExpenseNumberAsync(
                _dbContext,
                _documentNumberGenerator,
                ct);

            var expenseRecord = Expense.Create(
                expenseNumber: expenseNumber,
                expenseCategoryId: salaryHeader.Id,
                amount: payment.NetSalary,
                description: description,
                paymentMethod: payMethod,
                expenseDate: payment.PaymentDate,
                correlationId: correlationId,
                createdBy: actionUser,
                currency: "BHD",
                sourceAccountId: sourceAccountId,
                sourceBankId: sourceBankId,
                notes: payment.Remarks
            );

            expenseRecord.Submit();
            expenseRecord.Approve(actionUser, financialTxn.Id);

            _dbContext.Add(expenseRecord);
        }

        private async Task SyncPaidSalaryPaymentsToExpensesAsync(CancellationToken ct)
        {
            try
            {
                var paidPayments = await _dbContext.SalaryPayments
                    .Include(p => p.SalaryProfile)
                    .Where(p => p.Status == "Paid")
                    .ToListAsync(ct);

                if (!paidPayments.Any()) return;

                var dbCorrelations = await _dbContext.Expenses
                    .AsNoTracking()
                    .Where(e => e.CorrelationId != null && e.CorrelationId.StartsWith("SalaryPayout_"))
                    .Select(e => e.CorrelationId!)
                    .ToListAsync(ct);

                var existingSet = new HashSet<string>(dbCorrelations);
                var unSynced = paidPayments.Where(p => !existingSet.Contains($"SalaryPayout_{p.Id}")).ToList();
                if (!unSynced.Any()) return;

                var salaryHeader = await _dbContext.ExpenseHeaders
                    .FirstOrDefaultAsync(h => h.Name == "Staff Salary", ct);
                if (salaryHeader == null)
                {
                    salaryHeader = new ExpenseHeader
                    {
                        Name = "Staff Salary",
                        Category = "Expenses",
                        Description = "Operational staff salary and payroll payouts",
                        CreatedBy = 1,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    _dbContext.Add(salaryHeader);
                    await _dbContext.SaveChangesAsync(ct);
                }

                var allKeys = unSynced
                    .Where(p => p.SalaryProfile != null)
                    .Select(p => (p.SalaryProfile!.PortalType.ToLower(), p.SalaryProfile.PortalUserId))
                    .Distinct();
                var staffLookup = await GetStaffUserLookupAsync(allKeys, ct);

                foreach (var p in unSynced)
                {
                    string staffInfo = FormatStaffInfo(p.SalaryProfile, staffLookup);

                    var remarksStr = string.IsNullOrWhiteSpace(p.Remarks) ? string.Empty : $" - {p.Remarks}";
                    var description = $"Salary Payout{staffInfo} for {p.PayrollMonth:D2}/{p.PayrollYear}{remarksStr}";
                    var actionUser = p.PaidByUserId > 0 ? p.PaidByUserId : 1;

                    PaymentMethod payMethod = PaymentMethod.Cash;
                    if (string.Equals(p.PaymentMethod, "Bank Account", StringComparison.OrdinalIgnoreCase))
                    {
                        payMethod = PaymentMethod.Bank;
                    }

                    string expenseNumber = await ExpenseDocumentNumberHelper.GenerateUniqueExpenseNumberAsync(
                _dbContext,
                _documentNumberGenerator,
                ct);

                    var exp = Expense.Create(
                        expenseNumber: expenseNumber,
                        expenseCategoryId: salaryHeader.Id,
                        amount: p.NetSalary,
                        description: description,
                        paymentMethod: payMethod,
                        expenseDate: p.PaymentDate,
                        correlationId: $"SalaryPayout_{p.Id}",
                        createdBy: actionUser,
                        currency: "BHD",
                        sourceAccountId: p.CashAccountId,
                        sourceBankId: p.BankAccountId,
                        notes: p.Remarks
                    );

                    exp.Submit();
                    exp.Approve(actionUser, 0);

                    _dbContext.Add(exp);
                }

                await _dbContext.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SyncPaidSalaryPaymentsToExpensesAsync] Error: {ex.Message}");
            }
        }

        private async Task<string> BuildStaffInfoAsync(StaffSalaryProfile? profile, CancellationToken ct)
        {
            if (profile == null) return string.Empty;
            var key = (profile.PortalType.ToLower(), profile.PortalUserId);
            var staffLookup = await GetStaffUserLookupAsync(new[] { key }, ct);
            return FormatStaffInfo(profile, staffLookup);
        }

        private static string FormatStaffInfo(
            StaffSalaryProfile? profile,
            Dictionary<(string portalType, long portalUserId), (string? name, string? email, string? role)> staffLookup)
        {
            if (profile == null) return string.Empty;
            var key = (profile.PortalType.ToLower(), profile.PortalUserId);
            var resolvedName = staffLookup.TryGetValue(key, out var staffUser) && !string.IsNullOrWhiteSpace(staffUser.name)
                ? staffUser.name
                : profile.EmployeeName;

            var codeStr = string.IsNullOrWhiteSpace(profile.EmployeeCode) ? string.Empty : $" ({profile.EmployeeCode})";
            if (!string.IsNullOrWhiteSpace(resolvedName))
            {
                return $" to {resolvedName}{codeStr}";
            }
            if (!string.IsNullOrWhiteSpace(profile.EmployeeCode))
            {
                return $" to Employee {profile.EmployeeCode}";
            }
            return string.Empty;
        }

        private async Task<Dictionary<(string portalType, long portalUserId), (string? name, string? email, string? role)>> GetStaffUserLookupAsync(
            IEnumerable<(string portalType, long portalUserId)> keys,
            CancellationToken ct)
        {
            var lookup = new Dictionary<(string portalType, long portalUserId), (string? name, string? email, string? role)>();
            var keyList = keys.Distinct().ToList();
            if (!keyList.Any()) return lookup;

            var localUserIds = keyList.Where(k => string.Equals(k.portalType, "account", StringComparison.OrdinalIgnoreCase)).Select(k => k.portalUserId).Distinct().ToList();
            if (localUserIds.Any())
            {
                var localUsers = await _dbContext.Users.AsNoTracking().Where(u => localUserIds.Contains(u.Id)).ToListAsync(ct);
                foreach (var u in localUsers)
                {
                    lookup[("account", u.Id)] = (u.Name, u.Email, u.IsMasterAccountant() ? "Master Accountant" : "Accountant");
                }
            }

            var hasSalesKeys = keyList.Any(k => string.Equals(k.portalType, "sales", StringComparison.OrdinalIgnoreCase));
            if (hasSalesKeys)
            {
                try
                {
                    var salesUsers = await _salesPortalClient.GetSalesUsersAsync(ct);
                    if (salesUsers != null)
                    {
                        foreach (var su in salesUsers)
                        {
                            lookup[("sales", su.Id)] = (su.Name, su.Email, "Sales Staff");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GetStaffUserLookupAsync] Sales user lookup failed: {ex.Message}");
                }
            }

            var hasOpKeys = keyList.Any(k => string.Equals(k.portalType, "operational", StringComparison.OrdinalIgnoreCase));
            if (hasOpKeys)
            {
                try
                {
                    var opUsers = await _operationalPortalClient.GetOperationalUsersAsync(ct);
                    if (opUsers != null)
                    {
                        foreach (var ou in opUsers)
                        {
                            lookup[("operational", ou.Id)] = (ou.Name, ou.Email, "Operational Staff");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[GetStaffUserLookupAsync] Operational user lookup failed: {ex.Message}");
                }
            }

            return lookup;
        }

        public async Task<StaffWalletsDashboardResponse> GetStaffWalletsAsync(
            string? portalType = null,
            string? status = null,
            CancellationToken ct = default)
        {
            var query = _dbContext.StaffSalaryProfiles.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(portalType) && !string.Equals(portalType, "all", StringComparison.OrdinalIgnoreCase))
            {
                var pt = portalType.Trim().ToLower();
                query = query.Where(p => p.PortalType.ToLower() == pt);
            }

            if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            {
                var st = status.Trim().ToLower();
                query = query.Where(p => p.Status.ToLower() == st);
            }

            var profiles = await query.OrderBy(p => p.EmployeeName).ToListAsync(ct);
            if (!profiles.Any())
            {
                return new StaffWalletsDashboardResponse(0m, 0m, 0m, 0, 0, 0, new List<StaffWalletSummaryResponse>());
            }

            var profileIds = profiles.Select(p => p.Id).ToList();
            var staffLookup = await GetStaffUserLookupAsync(
                profiles.Select(p => (p.PortalType.ToLower(), p.PortalUserId)), ct);

            var allTxns = await _dbContext.StaffWalletTransactions
                .AsNoTracking()
                .Where(t => profileIds.Contains(t.SalaryProfileId))
                .OrderBy(t => t.CreatedAt)
                .ThenBy(t => t.Id)
                .Select(t => new WalletTxnSnapshot(
                    t.Id,
                    t.SalaryProfileId,
                    t.TransactionType,
                    t.Amount,
                    t.BalanceAfter,
                    t.PayrollMonth,
                    t.PayrollYear,
                    t.CreatedAt))
                .ToListAsync(ct);

            var txnsByProfile = allTxns
                .GroupBy(t => t.SalaryProfileId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var wallets = profiles.Select(p =>
            {
                staffLookup.TryGetValue((p.PortalType.ToLower(), p.PortalUserId), out var staffUser);
                txnsByProfile.TryGetValue(p.Id, out var profileTxns);

                var lastAccrual = profileTxns?
                    .Where(t => t.TransactionType == StaffWalletTransactionTypes.MonthlyAccrual)
                    .OrderByDescending(t => t.PayrollYear ?? 0)
                    .ThenByDescending(t => t.PayrollMonth ?? 0)
                    .ThenByDescending(t => t.Id)
                    .FirstOrDefault();

                var lastTxAt = profileTxns is { Count: > 0 }
                    ? profileTxns[^1].CreatedAt
                    : (DateTime?)null;

                var (periodAdvances, periodPaid) = ComputeOpenCyclePayments(p.Wallet, profileTxns, lastAccrual);

                return new StaffWalletSummaryResponse(
                    p.Id,
                    p.PortalType,
                    p.PortalUserId,
                    staffUser.name ?? p.EmployeeName,
                    staffUser.email ?? p.EmployeeEmail,
                    p.EmployeeCode,
                    p.BasicSalary,
                    p.DefaultMonthlyIncentive,
                    p.Currency,
                    p.Wallet,
                    StaffSalaryWalletHelper.GetWalletStatus(p.Wallet),
                    p.EffectiveFrom,
                    p.Status,
                    lastAccrual?.PayrollMonth,
                    lastAccrual?.PayrollYear,
                    lastTxAt,
                    p.Designation,
                    periodAdvances,
                    periodPaid);
            }).ToList();

            var totalOwed = wallets.Where(w => w.Wallet < 0m).Sum(w => Math.Abs(w.Wallet));
            var totalAdvances = wallets.Where(w => w.Wallet > 0m).Sum(w => w.Wallet);
            var netBalance = wallets.Sum(w => w.Wallet);
            var totalPeriodAdvances = wallets.Sum(w => w.PeriodAdvances);
            var periodAdvanceStaffCount = wallets.Count(w => w.PeriodAdvances > 0m);
            var totalPeriodPaidAmount = wallets.Sum(w => w.PeriodPaidAmount);
            var periodPaidStaffCount = wallets.Count(w => w.PeriodPaidAmount > 0m);

            return new StaffWalletsDashboardResponse(
                totalOwed,
                totalAdvances,
                netBalance,
                wallets.Count(w => w.Wallet < 0m),
                wallets.Count(w => w.Wallet > 0m),
                wallets.Count(w => w.Wallet == 0m),
                wallets,
                totalPeriodAdvances,
                periodAdvanceStaffCount,
                totalPeriodPaidAmount,
                periodPaidStaffCount);
        }

        private sealed record WalletTxnSnapshot(
            long Id,
            long SalaryProfileId,
            string TransactionType,
            decimal Amount,
            decimal BalanceAfter,
            int? PayrollMonth,
            int? PayrollYear,
            DateTime CreatedAt);

        /// <summary>
        /// Calculates advances and total payouts/deductions in the staff member's current unsettled payroll cycle.
        /// Resets automatically to zero once the wallet settles back to 0.000.
        /// </summary>
        private static (decimal PeriodAdvances, decimal PeriodPaidAmount) ComputeOpenCyclePayments(
            decimal currentWallet,
            List<WalletTxnSnapshot>? txns,
            WalletTxnSnapshot? lastAccrual)
        {
            if (currentWallet == 0m || txns == null || txns.Count == 0)
            {
                return (0m, 0m);
            }

            // Start after the most recent zeroed/settled point in the ledger
            int lastZeroIdx = -1;
            for (int i = txns.Count - 1; i >= 0; i--)
            {
                if (txns[i].BalanceAfter == 0m)
                {
                    lastZeroIdx = i;
                    break;
                }
            }

            int startIdx = lastZeroIdx + 1;
            if (startIdx >= txns.Count)
            {
                return (0m, 0m);
            }

            decimal periodAdvances = 0m;
            decimal periodPaid = 0m;

            for (int i = startIdx; i < txns.Count; i++)
            {
                var t = txns[i];
                if (t.Amount <= 0m)
                {
                    continue;
                }

                bool isCycleOutflow =
                    t.TransactionType == StaffWalletTransactionTypes.Advance ||
                    t.TransactionType == StaffWalletTransactionTypes.SalaryPayout ||
                    t.TransactionType == StaffWalletTransactionTypes.ExtraIncentivePayout ||
                    t.TransactionType == StaffWalletTransactionTypes.Deduction;

                if (!isCycleOutflow)
                {
                    continue;
                }

                if (lastAccrual != null)
                {
                    if (currentWallet > 0m)
                    {
                        // Still ahead of future accruals: only include entries recorded after the last accrual
                        if (t.Id <= lastAccrual.Id && t.CreatedAt <= lastAccrual.CreatedAt)
                        {
                            continue;
                        }
                    }
                    else if (lastAccrual.PayrollYear.HasValue && lastAccrual.PayrollMonth.HasValue &&
                             t.PayrollYear.HasValue && t.PayrollMonth.HasValue)
                    {
                        // Owed balance: only include entries from the latest accrued payroll period onward
                        int accrualYm = lastAccrual.PayrollYear.Value * 100 + lastAccrual.PayrollMonth.Value;
                        int txYm = t.PayrollYear.Value * 100 + t.PayrollMonth.Value;
                        if (txYm < accrualYm)
                        {
                            continue;
                        }
                    }
                }

                periodPaid += t.Amount;
                if (t.TransactionType == StaffWalletTransactionTypes.Advance)
                {
                    periodAdvances += t.Amount;
                }
            }

            return (periodAdvances, periodPaid);
        }

        public async Task<StaffWalletStatementResponse?> GetStaffWalletStatementAsync(
            long salaryProfileId,
            int? month = null,
            int? year = null,
            string? transactionType = null,
            CancellationToken ct = default)
        {
            var dashboard = await GetStaffWalletsAsync(status: "all", ct: ct);
            var summary = dashboard.Wallets.FirstOrDefault(w => w.SalaryProfileId == salaryProfileId);
            if (summary == null) return null;

            var txQuery = _dbContext.StaffWalletTransactions
                .AsNoTracking()
                .Where(t => t.SalaryProfileId == salaryProfileId);

            if (month.HasValue) txQuery = txQuery.Where(t => t.PayrollMonth == month.Value);
            if (year.HasValue) txQuery = txQuery.Where(t => t.PayrollYear == year.Value);
            if (!string.IsNullOrWhiteSpace(transactionType) && !string.Equals(transactionType, "all", StringComparison.OrdinalIgnoreCase))
            {
                var tt = transactionType.Trim().ToLower();
                txQuery = txQuery.Where(t => t.TransactionType.ToLower() == tt);
            }

            var txns = await txQuery
                .OrderByDescending(t => t.CreatedAt)
                .ThenByDescending(t => t.Id)
                .ToListAsync(ct);

            return new StaffWalletStatementResponse(
                summary,
                txns.Select(StaffSalaryWalletHelper.MapTransaction).ToList());
        }

        public async Task<StaffWalletStatementResponse?> GetStaffWalletStatementByIdentityAsync(
            string portalType,
            long? portalUserId,
            string? email,
            int? month = null,
            int? year = null,
            string? transactionType = null,
            CancellationToken ct = default)
        {
            var normalizedPortal = string.IsNullOrWhiteSpace(portalType)
                ? "Sales"
                : portalType.Trim().ToLowerInvariant();

            var candidates = await _dbContext.StaffSalaryProfiles
                .AsNoTracking()
                .Where(p => p.PortalType.ToLower() == normalizedPortal)
                .ToListAsync(ct);

            var profile = candidates
                .Where(p => portalUserId.HasValue && portalUserId.Value > 0 && p.PortalUserId == portalUserId.Value)
                .OrderByDescending(p => string.Equals(p.Status, "Active", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(p => p.Id)
                .FirstOrDefault();

            var cleanEmail = email?.Trim();
            if (profile == null && !string.IsNullOrWhiteSpace(cleanEmail))
            {
                profile = candidates
                    .Where(p => string.Equals(p.EmployeeEmail?.Trim(), cleanEmail, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(p => string.Equals(p.Status, "Active", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(p => p.Id)
                    .FirstOrDefault();
            }

            if (profile == null) return null;

            return await GetStaffWalletStatementAsync(profile.Id, month, year, transactionType, ct);
        }

        public async Task<IEnumerable<MonthlyAccrualPreviewItemResponse>> PreviewMonthlyAccrualAsync(
            int month,
            int year,
            CancellationToken ct = default)
        {
            ValidatePeriod(month, year);

            var profiles = await _dbContext.StaffSalaryProfiles
                .AsNoTracking()
                .Where(p => p.Status == "Active")
                .OrderBy(p => p.EmployeeName)
                .ToListAsync(ct);

            if (!profiles.Any()) return Enumerable.Empty<MonthlyAccrualPreviewItemResponse>();

            var accruedIds = await _dbContext.StaffWalletTransactions
                .AsNoTracking()
                .Where(t => t.TransactionType == StaffWalletTransactionTypes.MonthlyAccrual &&
                            t.PayrollMonth == month &&
                            t.PayrollYear == year)
                .Select(t => t.SalaryProfileId)
                .ToListAsync(ct);
            var accruedSet = new HashSet<long>(accruedIds);

            var staffLookup = await GetStaffUserLookupAsync(
                profiles.Select(p => (p.PortalType.ToLower(), p.PortalUserId)), ct);

            return profiles.Select(p =>
            {
                staffLookup.TryGetValue((p.PortalType.ToLower(), p.PortalUserId), out var staffUser);
                return new MonthlyAccrualPreviewItemResponse(
                    p.Id,
                    staffUser.name ?? p.EmployeeName,
                    p.EmployeeCode,
                    p.PortalType,
                    p.BasicSalary,
                    p.DefaultMonthlyIncentive,
                    p.Wallet,
                    accruedSet.Contains(p.Id),
                    p.EffectiveFrom);
            }).ToList();
        }

        public async Task<RunMonthlyAccrualResponse> RunMonthlyAccrualAsync(
            RunMonthlyAccrualRequest request,
            long actorUserId,
            CancellationToken ct = default)
        {
            ValidatePeriod(request.PayrollMonth, request.PayrollYear);

            var periodEnd = new DateTime(request.PayrollYear, request.PayrollMonth, DateTime.DaysInMonth(request.PayrollYear, request.PayrollMonth), 23, 59, 59);
            var requestedMap = request.Items?
                .GroupBy(i => i.SalaryProfileId)
                .ToDictionary(g => g.Key, g => g.Last());

            var query = _dbContext.StaffSalaryProfiles.Where(p => p.Status == "Active");
            if (requestedMap != null && requestedMap.Count > 0)
            {
                var targetIds = requestedMap.Keys.ToList();
                query = query.Where(p => targetIds.Contains(p.Id));
            }

            var profiles = await query.OrderBy(p => p.Id).ToListAsync(ct);
            var accruedIds = await _dbContext.StaffWalletTransactions
                .AsNoTracking()
                .Where(t => t.TransactionType == StaffWalletTransactionTypes.MonthlyAccrual &&
                            t.PayrollMonth == request.PayrollMonth &&
                            t.PayrollYear == request.PayrollYear)
                .Select(t => t.SalaryProfileId)
                .ToListAsync(ct);
            var accruedSet = new HashSet<long>(accruedIds);

            var createdTxns = new List<StaffWalletTransaction>();
            int skippedCount = 0;
            decimal totalAccrued = 0m;

            foreach (var profile in profiles)
            {
                if (accruedSet.Contains(profile.Id) || profile.EffectiveFrom.Date > periodEnd.Date)
                {
                    skippedCount++;
                    continue;
                }

                MonthlyAccrualItemRequest? item = null;
                requestedMap?.TryGetValue(profile.Id, out item);

                decimal baseSalaryAndFixedInc = profile.BasicSalary + profile.DefaultMonthlyIncentive;
                decimal extraInc = Math.Max(0m, item?.ExtraIncentive ?? 0m);
                decimal deduction = Math.Max(0m, item?.Deduction ?? 0m);

                if (baseSalaryAndFixedInc == 0m && extraInc == 0m && deduction == 0m)
                {
                    skippedCount++;
                    continue;
                }

                if (baseSalaryAndFixedInc > 0m)
                {
                    var accrualDesc = $"Monthly salary accrual ({request.PayrollMonth:D2}/{request.PayrollYear})";
                    var accrualTxn = StaffSalaryWalletHelper.ApplySignedWalletEntry(
                        _dbContext,
                        profile,
                        StaffWalletTransactionTypes.MonthlyAccrual,
                        -baseSalaryAndFixedInc,
                        accrualDesc,
                        actorUserId,
                        payrollMonth: request.PayrollMonth,
                        payrollYear: request.PayrollYear,
                        remarks: item?.Remarks,
                        transactionDate: request.TransactionDate);
                    createdTxns.Add(accrualTxn);
                    totalAccrued += baseSalaryAndFixedInc;
                }

                if (extraInc > 0m)
                {
                    var incTxn = StaffSalaryWalletHelper.ApplySignedWalletEntry(
                        _dbContext,
                        profile,
                        StaffWalletTransactionTypes.ExtraIncentiveAccrual,
                        -extraInc,
                        $"Extra incentive ({request.PayrollMonth:D2}/{request.PayrollYear})",
                        actorUserId,
                        payrollMonth: request.PayrollMonth,
                        payrollYear: request.PayrollYear,
                        remarks: item?.Remarks,
                        transactionDate: request.TransactionDate);
                    createdTxns.Add(incTxn);
                    totalAccrued += extraInc;
                }

                if (deduction > 0m)
                {
                    var dedTxn = StaffSalaryWalletHelper.ApplySignedWalletEntry(
                        _dbContext,
                        profile,
                        StaffWalletTransactionTypes.Deduction,
                        deduction,
                        $"Salary deduction ({request.PayrollMonth:D2}/{request.PayrollYear})",
                        actorUserId,
                        payrollMonth: request.PayrollMonth,
                        payrollYear: request.PayrollYear,
                        remarks: item?.Remarks,
                        transactionDate: request.TransactionDate);
                    createdTxns.Add(dedTxn);
                    totalAccrued -= deduction;
                }
            }

            if (createdTxns.Count > 0)
            {
                await _dbContext.SaveChangesAsync(ct);
            }

            return new RunMonthlyAccrualResponse(
                request.PayrollMonth,
                request.PayrollYear,
                createdTxns.Count(t => t.TransactionType == StaffWalletTransactionTypes.MonthlyAccrual),
                skippedCount,
                totalAccrued,
                createdTxns.Select(StaffSalaryWalletHelper.MapTransaction).ToList());
        }

        public async Task<StaffWalletTransactionResponse> RecordWalletAdjustmentAsync(
            long salaryProfileId,
            WalletAdjustmentRequest request,
            long actorUserId,
            CancellationToken ct = default)
        {
            var profile = await _dbContext.StaffSalaryProfiles.FirstOrDefaultAsync(p => p.Id == salaryProfileId, ct);
            if (profile == null)
            {
                throw new KeyNotFoundException($"Salary profile #{salaryProfileId} not found.");
            }

            if (request.PayrollMonth.HasValue || request.PayrollYear.HasValue)
            {
                if (!request.PayrollMonth.HasValue || !request.PayrollYear.HasValue)
                    throw new InvalidOperationException("Both PayrollMonth and PayrollYear must be provided together.");
                ValidatePeriod(request.PayrollMonth.Value, request.PayrollYear.Value);
            }

            var adjType = (request.AdjustmentType ?? string.Empty).Trim();
            decimal signedDelta;
            string txType;
            string defaultDesc;

            if (string.Equals(adjType, "OpeningBalance", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Amount == 0m)
                    throw new InvalidOperationException("Opening balance amount must be non-zero.");
                signedDelta = request.Amount;
                txType = StaffWalletTransactionTypes.OpeningBalance;
                defaultDesc = "Opening balance carried forward from previous period";
            }
            else if (string.Equals(adjType, "ExtraIncentive", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Amount <= 0m)
                    throw new InvalidOperationException("Extra incentive amount must be greater than zero.");
                signedDelta = -request.Amount;
                txType = StaffWalletTransactionTypes.ExtraIncentiveAccrual;
                defaultDesc = "Extra incentive credited to salary wallet";
            }
            else if (string.Equals(adjType, "Deduction", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Amount <= 0m)
                    throw new InvalidOperationException("Deduction amount must be greater than zero.");
                signedDelta = request.Amount;
                txType = StaffWalletTransactionTypes.Deduction;
                defaultDesc = "Salary deduction applied";
            }
            else if (string.Equals(adjType, "Adjustment", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Amount == 0m)
                    throw new InvalidOperationException("Adjustment amount must be non-zero.");
                signedDelta = request.Amount;
                txType = StaffWalletTransactionTypes.Adjustment;
                defaultDesc = "Manual salary wallet adjustment";
            }
            else
            {
                throw new InvalidOperationException("Invalid AdjustmentType. Supported: 'OpeningBalance', 'ExtraIncentive', 'Deduction', 'Adjustment'.");
            }

            var desc = string.IsNullOrWhiteSpace(request.Description) ? defaultDesc : request.Description.Trim();
            var txn = StaffSalaryWalletHelper.ApplySignedWalletEntry(
                _dbContext,
                profile,
                txType,
                signedDelta,
                desc,
                actorUserId,
                payrollMonth: request.PayrollMonth,
                payrollYear: request.PayrollYear,
                remarks: request.Remarks,
                transactionDate: request.TransactionDate);

            await _dbContext.SaveChangesAsync(ct);

            return StaffSalaryWalletHelper.MapTransaction(txn);
        }

        public async Task<PayrollScheduleResponse> GetPayrollScheduleAsync(CancellationToken ct = default)
        {
            var setting = await _dbContext.PayrollSettings.AsNoTracking().OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
            if (setting == null)
            {
                setting = new PayrollSetting();
            }

            return MapScheduleResponse(setting);
        }

        public async Task<PayrollScheduleResponse> UpdatePayrollScheduleAsync(
            UpdatePayrollScheduleRequest request,
            long actorUserId,
            CancellationToken ct = default)
        {
            if (request.AccrualDayOfMonth is < 1 or > 31)
                throw new InvalidOperationException("Accrual day of month must be between 1 and 31.");
            if (request.AccrualHourAst is < 0 or > 23)
                throw new InvalidOperationException("Accrual hour (AST) must be between 0 and 23.");

            var setting = await _dbContext.PayrollSettings.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
            if (setting == null)
            {
                setting = new PayrollSetting();
                _dbContext.Add(setting);
            }

            setting.AutoAccrualEnabled = request.AutoAccrualEnabled;
            setting.UseLastDayOfMonth = request.UseLastDayOfMonth;
            setting.AccrualDayOfMonth = request.UseLastDayOfMonth ? 31 : request.AccrualDayOfMonth;
            setting.AccrualHourAst = request.AccrualHourAst;
            setting.UpdatedBy = actorUserId > 0 ? actorUserId : 1L;
            setting.UpdatedAt = DateTime.UtcNow;

            await _dbContext.SaveChangesAsync(ct);

            return MapScheduleResponse(setting);
        }

        internal static DateTime ComputeScheduledTriggerAst(int year, int month, bool useLastDayOfMonth, int dayOfMonth, int hourAst)
        {
            int daysInMonth = DateTime.DaysInMonth(year, month);
            int effectiveDay = useLastDayOfMonth ? daysInMonth : Math.Clamp(dayOfMonth, 1, daysInMonth);
            return new DateTime(year, month, effectiveDay, Math.Clamp(hourAst, 0, 23), 0, 0);
        }

        private static PayrollScheduleResponse MapScheduleResponse(PayrollSetting setting)
        {
            var nowAst = Domain.Common.BahrainTime.Now;
            var thisMonthTrigger = ComputeScheduledTriggerAst(
                nowAst.Year, nowAst.Month, setting.UseLastDayOfMonth, setting.AccrualDayOfMonth, setting.AccrualHourAst);
            var nextMonth = new DateTime(nowAst.Year, nowAst.Month, 1).AddMonths(1);
            var nextRunAst = nowAst < thisMonthTrigger
                ? thisMonthTrigger
                : ComputeScheduledTriggerAst(nextMonth.Year, nextMonth.Month, setting.UseLastDayOfMonth, setting.AccrualDayOfMonth, setting.AccrualHourAst);

            var nextRunAstOffset = new DateTimeOffset(
                DateTime.SpecifyKind(nextRunAst, DateTimeKind.Unspecified),
                Domain.Common.BahrainTime.TimeZone.GetUtcOffset(nextRunAst));

            return new PayrollScheduleResponse(
                setting.AutoAccrualEnabled,
                setting.UseLastDayOfMonth,
                setting.AccrualDayOfMonth,
                setting.AccrualHourAst,
                nextRunAstOffset,
                setting.UpdatedAt);
        }

        private static string NormalizePayoutType(string? payoutType)
        {
            if (string.IsNullOrWhiteSpace(payoutType)) return "SalaryPayout";
            var clean = payoutType.Trim();
            if (string.Equals(clean, "Advance", StringComparison.OrdinalIgnoreCase)) return "Advance";
            if (string.Equals(clean, "ExtraIncentive", StringComparison.OrdinalIgnoreCase)) return "ExtraIncentive";
            if (string.Equals(clean, "SalaryPayout", StringComparison.OrdinalIgnoreCase)) return "SalaryPayout";
            throw new InvalidOperationException("Invalid PayoutType. Supported: 'SalaryPayout', 'Advance', 'ExtraIncentive'.");
        }

        private static void ValidatePeriod(int month, int year)
        {
            if (month is < 1 or > 12)
                throw new InvalidOperationException("PayrollMonth must be between 1 and 12.");
            if (year is < 2000 or > 2100)
                throw new InvalidOperationException("PayrollYear must be between 2000 and 2100.");
        }
    }
}