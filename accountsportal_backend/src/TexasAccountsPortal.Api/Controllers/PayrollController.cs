using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Payroll;

namespace TexasAccountsPortal.Api.Controllers
{
    [Authorize(Policy = "RequireAccountant")]
    [ApiController]
    [Route("api/[controller]")]
    public class PayrollController : ApiControllerBase
    {
        private readonly IPayrollService _payrollService;

        public PayrollController(IPayrollService payrollService)
        {
            _payrollService = payrollService ?? throw new ArgumentNullException(nameof(payrollService));
        }


        /// <summary>
        /// GET /api/payroll/profiles
        /// Returns staff salary profiles with optional filtering by portalType and status.
        /// </summary>
        [HttpGet("profiles")]
        public async Task<ActionResult<IEnumerable<SalaryProfileResponse>>> GetSalaryProfiles(
            [FromQuery] string? portalType = null,
            [FromQuery] string? status = null,
            CancellationToken ct = default)
        {
            var profiles = await _payrollService.GetSalaryProfilesAsync(portalType, status, ct);
            return Ok(profiles);
        }

        /// <summary>
        /// GET /api/payroll/profiles/{id}
        /// Returns a single staff salary profile by ID.
        /// </summary>
        [HttpGet("profiles/{id:long}")]
        public async Task<ActionResult<SalaryProfileResponse>> GetSalaryProfileById([FromRoute] long id, CancellationToken ct = default)
        {
            var profile = await _payrollService.GetSalaryProfileByIdAsync(id, ct);
            if (profile == null) return NotFound(new { Message = $"Salary profile #{id} not found." });
            return Ok(profile);
        }

        /// <summary>
        /// POST /api/payroll/profiles
        /// Creates a new active salary profile for a staff member.
        /// </summary>
        [HttpPost("profiles")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<SalaryProfileResponse>> CreateSalaryProfile(
            [FromBody] CreateSalaryProfileRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var created = await _payrollService.CreateSalaryProfileAsync(request, ct);
                return CreatedAtAction(nameof(GetSalaryProfileById), new { id = created.Id }, created);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/payroll/profiles/{id}
        /// Updates an existing salary profile and records a SalaryRevision history entry.
        /// </summary>
        [HttpPut("profiles/{id:long}")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<SalaryProfileResponse>> UpdateSalaryProfile(
            [FromRoute] long id,
            [FromBody] UpdateSalaryProfileRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var updated = await _payrollService.UpdateSalaryProfileAsync(id, request, GetCurrentUserId(), ct);
                return Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/payroll/profiles/{id}/status
        /// Activates or deactivates an existing salary profile without deleting historical payouts.
        /// </summary>
        [HttpPut("profiles/{id:long}/status")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<SalaryProfileResponse>> UpdateSalaryProfileStatus(
            [FromRoute] long id,
            [FromBody] UpdateSalaryProfileStatusRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var updated = await _payrollService.UpdateSalaryProfileStatusAsync(id, request, GetCurrentUserId(), ct);
                return Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// GET /api/payroll/profiles/{id}/revisions
        /// Returns revision history for a salary profile.
        /// </summary>
        [HttpGet("profiles/{id:long}/revisions")]
        public async Task<ActionResult<IEnumerable<SalaryRevisionResponse>>> GetSalaryRevisions([FromRoute] long id, CancellationToken ct = default)
        {
            var revisions = await _payrollService.GetSalaryRevisionsAsync(id, ct);
            return Ok(revisions);
        }

        /// <summary>
        /// GET /api/payroll/payments
        /// Returns salary payouts with optional filters (status, month, year, portalType).
        /// </summary>
        [HttpGet("payments")]
        public async Task<ActionResult<IEnumerable<SalaryPaymentResponse>>> GetSalaryPayments(
            [FromQuery] string? status = null,
            [FromQuery] int? month = null,
            [FromQuery] int? year = null,
            [FromQuery] string? portalType = null,
            [FromQuery] DateTime? startDate = null,
            [FromQuery] DateTime? endDate = null,
            [FromQuery] int? page = null,
            [FromQuery] int? pageSize = null,
            CancellationToken ct = default)
        {
            var payments = await _payrollService.GetSalaryPaymentsAsync(
                status, month, year, portalType, startDate, endDate, page, pageSize, ct);
            return Ok(payments);
        }

        /// <summary>
        /// GET /api/payroll/payments/{id}
        /// Returns a single salary payment record.
        /// </summary>
        [HttpGet("payments/{id:long}")]
        public async Task<ActionResult<SalaryPaymentResponse>> GetSalaryPaymentById([FromRoute] long id, CancellationToken ct = default)
        {
            var payment = await _payrollService.GetSalaryPaymentByIdAsync(id, ct);
            if (payment == null) return NotFound(new { Message = $"Salary payment #{id} not found." });
            return Ok(payment);
        }

        /// <summary>
        /// POST /api/payroll/payments
        /// Creates a new salary payment payout (Pending or Paid).
        /// </summary>
        [HttpPost("payments")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<SalaryPaymentResponse>> CreateSalaryPayment(
            [FromBody] CreateSalaryPaymentRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var created = await _payrollService.CreateSalaryPaymentAsync(request, GetCurrentUserId(), ct);
                return CreatedAtAction(nameof(GetSalaryPaymentById), new { id = created.Id }, created);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/payroll/payments/{id}/assign-account
        /// Normal/Master Accountant assigns the source Cash or Bank account to a pending HR payout,
        /// moving it into Pending status for Master Accountant final approval.
        /// </summary>
        [HttpPut("payments/{id:long}/assign-account")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<SalaryPaymentResponse>> AssignSalaryPaymentAccount(
            [FromRoute] long id,
            [FromBody] AssignSalaryPaymentAccountRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var updated = await _payrollService.AssignSalaryPaymentAccountAsync(id, request, GetCurrentUserId(), ct);
                return Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/payroll/payments/{id}/status
        /// Master Accountant updates pending salary payment status to 'Paid' or 'Cancelled'.
        /// </summary>
        [HttpPut("payments/{id:long}/status")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<SalaryPaymentResponse>> UpdateSalaryPaymentStatus(
            [FromRoute] long id,
            [FromBody] UpdateSalaryPaymentStatusRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var updated = await _payrollService.UpdateSalaryPaymentStatusAsync(id, request, GetCurrentUserId(), ct);
                return Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// GET /api/payroll/wallets
        /// Returns staff salary wallet balances and aggregate owed/advance totals.
        /// </summary>
        [HttpGet("wallets")]
        public async Task<ActionResult<StaffWalletsDashboardResponse>> GetStaffWallets(
            [FromQuery] string? portalType = null,
            [FromQuery] string? status = "Active",
            CancellationToken ct = default)
        {
            var result = await _payrollService.GetStaffWalletsAsync(portalType, status, ct);
            return Ok(result);
        }

        /// <summary>
        /// GET /api/payroll/wallets/{profileId}/statement
        /// Returns the chronological wallet ledger for a staff salary profile.
        /// </summary>
        [HttpGet("wallets/{profileId:long}/statement")]
        public async Task<ActionResult<StaffWalletStatementResponse>> GetStaffWalletStatement(
            [FromRoute] long profileId,
            [FromQuery] int? month = null,
            [FromQuery] int? year = null,
            [FromQuery] string? type = null,
            CancellationToken ct = default)
        {
            var statement = await _payrollService.GetStaffWalletStatementAsync(profileId, month, year, type, ct);
            if (statement == null) return NotFound(new { Message = $"Salary profile #{profileId} not found." });
            return Ok(statement);
        }

        /// <summary>
        /// GET /api/payroll/my-wallet
        /// Returns the authenticated Accounts Portal staff member's own salary wallet balance and statement.
        /// </summary>
        [HttpGet("my-wallet")]
        public async Task<ActionResult<SelfSalaryWalletResponse>> GetMySalaryWallet(
            [FromQuery] int? month = null,
            [FromQuery] int? year = null,
            [FromQuery] string? type = null,
            CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            var email = GetCurrentUserEmail();
            if (userId <= 0 && string.IsNullOrWhiteSpace(email))
                return Unauthorized();

            var statement = await _payrollService.GetStaffWalletStatementByIdentityAsync(
                "Account",
                userId > 0 ? userId : null,
                email,
                month,
                year,
                type,
                ct);

            if (statement == null)
                return Ok(new SelfSalaryWalletResponse(false, null, new List<StaffWalletTransactionResponse>()));

            return Ok(new SelfSalaryWalletResponse(true, statement.Profile, statement.Transactions));
        }

        /// <summary>
        /// GET /api/payroll/accruals/preview
        /// Previews active salary profiles eligible for monthly accrual.
        /// </summary>
        [HttpGet("accruals/preview")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<IEnumerable<MonthlyAccrualPreviewItemResponse>>> PreviewMonthlyAccrual(
            [FromQuery] int month,
            [FromQuery] int year,
            CancellationToken ct = default)
        {
            try
            {
                var items = await _payrollService.PreviewMonthlyAccrualAsync(month, year, ct);
                return Ok(items);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// POST /api/payroll/accruals
        /// Posts monthly salary accruals (-BasicSalary - DefaultMonthlyIncentive + optional adjustments) idempotently.
        /// </summary>
        [HttpPost("accruals")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<RunMonthlyAccrualResponse>> RunMonthlyAccrual(
            [FromBody] RunMonthlyAccrualRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var result = await _payrollService.RunMonthlyAccrualAsync(request, GetCurrentUserId(), ct);
                return Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// POST /api/payroll/wallets/{profileId}/adjustments
        /// Posts an OpeningBalance, ExtraIncentive, Deduction, or Adjustment entry to a staff wallet.
        /// </summary>
        [HttpPost("wallets/{profileId:long}/adjustments")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<StaffWalletTransactionResponse>> RecordWalletAdjustment(
            [FromRoute] long profileId,
            [FromBody] WalletAdjustmentRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var result = await _payrollService.RecordWalletAdjustmentAsync(profileId, request, GetCurrentUserId(), ct);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        /// <summary>
        /// GET /api/payroll/schedule
        /// Returns the configured automatic salary wallet accrual schedule.
        /// </summary>
        [HttpGet("schedule")]
        public async Task<ActionResult<PayrollScheduleResponse>> GetPayrollSchedule(CancellationToken ct = default)
        {
            var schedule = await _payrollService.GetPayrollScheduleAsync(ct);
            return Ok(schedule);
        }

        /// <summary>
        /// PUT /api/payroll/schedule
        /// Updates the automatic monthly salary wallet reset/accrual day and hour (AST).
        /// </summary>
        [HttpPut("schedule")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<PayrollScheduleResponse>> UpdatePayrollSchedule(
            [FromBody] UpdatePayrollScheduleRequest request,
            CancellationToken ct = default)
        {
            try
            {
                var updated = await _payrollService.UpdatePayrollScheduleAsync(request, GetCurrentUserId(), ct);
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }
    }
}
