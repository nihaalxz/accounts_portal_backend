using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.SupplierPayments;

namespace TexasAccountsPortal.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/supplier-payment-cancellations")]
    public class SupplierPaymentCancellationsController : ApiControllerBase
    {
        private readonly ISupplierPaymentCancellationService _service;

        public SupplierPaymentCancellationsController(ISupplierPaymentCancellationService service)
        {
            _service = service;
        }

        private bool IsMasterAccountant()
        {
            var roleClaim = User.FindFirst("UserType")?.Value
                         ?? User.FindFirst(ClaimTypes.Role)?.Value
                         ?? string.Empty;
            return roleClaim.Replace(" ", "_").Equals("master_accountant", StringComparison.OrdinalIgnoreCase);
        }

        [HttpPost]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<SupplierPaymentCancellationResponse>> CreateRequest(
            [FromBody] CreateSupplierPaymentCancellationRequest request,
            CancellationToken ct = default)
        {
            if (request == null)
                return BadRequest(new { Message = "Request payload is required." });

            try
            {
                var response = await _service.CreateRequestAsync(
                    request,
                    GetCurrentUserId(),
                    IsMasterAccountant(),
                    ct);
                return Ok(response);
            }
            catch (UnauthorizedAccessException ex)
            {
                return StatusCode(403, new { Message = ex.Message });
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [HttpGet("booking")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<IReadOnlyList<SupplierPaymentCancellationResponse>>> GetByBooking(
            [FromQuery] string serviceType,
            [FromQuery] string externalReference,
            [FromQuery] string? documentNumber = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(externalReference) && string.IsNullOrWhiteSpace(documentNumber))
                return BadRequest(new { Message = "externalReference or documentNumber is required." });

            var items = await _service.GetByBookingAsync(serviceType, externalReference, documentNumber, ct);
            return Ok(items);
        }

        [HttpGet]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<SupplierPaymentCancellationListResponse>> GetList(
            [FromQuery] string? status = "Pending",
            [FromQuery] string? serviceType = null,
            [FromQuery] string? search = null,
            [FromQuery] DateTime? startDate = null,
            [FromQuery] DateTime? endDate = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            CancellationToken ct = default)
        {
            var res = await _service.GetListAsync(status, serviceType, search, startDate, endDate, page, pageSize, ct);
            return Ok(res);
        }

        [HttpGet("pending-count")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<IActionResult> GetPendingCount(CancellationToken ct = default)
        {
            var count = await _service.GetPendingCountAsync(ct);
            return Ok(new { count });
        }

        [HttpPost("{id:long}/approve")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<SupplierPaymentCancellationResponse>> Approve(
            long id,
            [FromBody] ReviewSupplierPaymentCancellationRequest? request,
            CancellationToken ct = default)
        {
            try
            {
                var res = await _service.ApproveAsync(id, request, GetCurrentUserId(), ct);
                return Ok(res);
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

        [HttpPost("{id:long}/reject")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<SupplierPaymentCancellationResponse>> Reject(
            long id,
            [FromBody] ReviewSupplierPaymentCancellationRequest? request,
            CancellationToken ct = default)
        {
            try
            {
                var res = await _service.RejectAsync(id, request, GetCurrentUserId(), ct);
                return Ok(res);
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
    }
}
