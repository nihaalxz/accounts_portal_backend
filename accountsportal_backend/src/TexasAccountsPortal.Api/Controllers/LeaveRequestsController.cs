using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;

namespace TexasAccountsPortal.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/leave-requests")]
    public class LeaveRequestsController : ApiControllerBase
    {
        private readonly IHrPortalClient _hrPortalClient;
        private readonly IPayrollService _payrollService;
        private readonly IAccountsDbContext _db;

        public LeaveRequestsController(
            IHrPortalClient hrPortalClient,
            IPayrollService payrollService,
            IAccountsDbContext db)
        {
            _hrPortalClient = hrPortalClient;
            _payrollService = payrollService;
            _db = db;
        }

        [HttpGet("my-wallet")]
        public async Task<IActionResult> GetMySalaryWallet(CancellationToken ct = default)
        {
            var statement = await _payrollService.GetStaffWalletStatementByIdentityAsync(
                "Account",
                GetCurrentUserId(),
                GetCurrentUserEmail(),
                null,
                null,
                null,
                ct);

            if (statement == null)
                return NotFound(new { Message = "No salary profile configured for your account yet." });

            return Ok(statement);
        }

        [HttpGet]
        public async Task<IActionResult> GetMyLeaveRequests(CancellationToken ct = default)
        {
            try
            {
                var list = await _hrPortalClient.GetStaffLeaveRequestsAsync("Account", GetCurrentUserId(), GetCurrentUserEmail(), ct);
                return Ok(list);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [HttpPost]
        [RequestSizeLimit(25 * 1024 * 1024)]
        public async Task<IActionResult> SubmitLeaveRequest(
            [FromForm] string leaveType,
            [FromForm] string durationType,
            [FromForm] string? halfDaySession,
            [FromForm] DateTime startDate,
            [FromForm] DateTime? endDate,
            [FromForm] decimal? totalDays,
            [FromForm] string description,
            [FromForm] List<IFormFile>? proofs,
            CancellationToken ct = default)
        {
            var userId = GetCurrentUserId();
            var email = GetCurrentUserEmail();
            var userEntity = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            var staffName = userEntity?.Name
                ?? User.FindFirstValue(ClaimTypes.Name)
                ?? User.FindFirstValue("name")
                ?? email;
            var staffEmail = !string.IsNullOrWhiteSpace(userEntity?.Email) ? userEntity.Email : email;

            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("Account"), "portalType");
            form.Add(new StringContent(userId.ToString()), "portalUserId");
            form.Add(new StringContent(staffName ?? string.Empty), "staffName");
            form.Add(new StringContent(staffEmail ?? string.Empty), "staffEmail");
            form.Add(new StringContent(leaveType ?? string.Empty), "leaveType");
            form.Add(new StringContent(durationType ?? string.Empty), "durationType");
            if (!string.IsNullOrWhiteSpace(halfDaySession))
                form.Add(new StringContent(halfDaySession), "halfDaySession");
            form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
            if (endDate.HasValue)
                form.Add(new StringContent(endDate.Value.ToString("yyyy-MM-dd")), "endDate");
            if (totalDays.HasValue)
                form.Add(new StringContent(totalDays.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), "totalDays");
            form.Add(new StringContent(description ?? string.Empty), "description");

            var disposables = new List<IDisposable>();
            try
            {
                if (proofs != null)
                {
                    foreach (var file in proofs)
                    {
                        if (file == null || file.Length <= 0) continue;
                        var stream = file.OpenReadStream();
                        disposables.Add(stream);
                        var content = new StreamContent(stream);
                        content.Headers.ContentType = new MediaTypeHeaderValue(
                            string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType);
                        form.Add(content, "proofs", file.FileName);
                    }
                }

                var created = await _hrPortalClient.SubmitStaffLeaveRequestAsync(form, ct);
                return Ok(created);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
            finally
            {
                foreach (var d in disposables) d.Dispose();
            }
        }

        [HttpPut("{id:long}/cancel")]
        public async Task<IActionResult> CancelLeaveRequest([FromRoute] long id, CancellationToken ct = default)
        {
            try
            {
                var updated = await _hrPortalClient.CancelStaffLeaveRequestAsync(id, "Account", GetCurrentUserId(), GetCurrentUserEmail(), ct);
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [HttpGet("{id:long}/proofs/{proofId:long}")]
        public async Task<IActionResult> ViewProof([FromRoute] long id, [FromRoute] long proofId, CancellationToken ct = default)
        {
            var proof = await _hrPortalClient.OpenLeaveProofAsync(id, proofId, ct);
            if (proof == null) return NotFound(new { Message = "Proof file not found." });

            Response.Headers.Append("Content-Disposition", $"inline; filename=\"{proof.Value.FileName}\"");
            return File(proof.Value.Bytes, proof.Value.ContentType);
        }
    }
}
