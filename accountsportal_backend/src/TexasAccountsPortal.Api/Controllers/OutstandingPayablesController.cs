using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Expenses;
using TexasAccountsPortal.Contracts.OutstandingPayables;

namespace TexasAccountsPortal.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/outstanding-payables")]
    public class OutstandingPayablesController : ApiControllerBase
    {
        private readonly IOutstandingPayablesService _service;

        public OutstandingPayablesController(IOutstandingPayablesService service)
        {
            _service = service;
        }

        [HttpGet]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<OutstandingPayablesOverviewResponse>> GetOverview(
            [FromQuery] string? type = null,
            [FromQuery] string? status = null,
            [FromQuery] string? search = null,
            [FromQuery] bool includeSettled = true,
            CancellationToken cancellationToken = default)
        {
            var result = await _service.GetOverviewAsync(type, status, search, includeSettled, cancellationToken);
            return Ok(result);
        }

        [HttpGet("{expenseHeaderId:long}")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<OutstandingPayableDetailResponse>> GetDetail(
            long expenseHeaderId,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var result = await _service.GetDetailAsync(expenseHeaderId, cancellationToken);
                if (result == null)
                    return NotFound(new { Message = $"Liability header #{expenseHeaderId} not found." });
                return Ok(result);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [HttpPut("{expenseHeaderId:long}")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<OutstandingPayableItemResponse>> UpsertProfile(
            long expenseHeaderId,
            [FromBody] UpsertOutstandingPayableRequest request,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var result = await _service.UpsertProfileAsync(expenseHeaderId, request, GetCurrentUserId(), cancellationToken);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [HttpPost("{expenseHeaderId:long}/adjust-due")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<OutstandingPayableItemResponse>> AdjustDue(
            long expenseHeaderId,
            [FromBody] AdjustOutstandingPayableDueRequest request,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var result = await _service.AdjustDueAsync(expenseHeaderId, request, GetCurrentUserId(), cancellationToken);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [HttpPost("{expenseHeaderId:long}/pay")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<ExpenseResponse>> RecordPayment(
            long expenseHeaderId,
            [FromBody] PayOutstandingPayableRequest request,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var correlationId = HttpContext.Request.Headers["X-Correlation-ID"].ToString();
                if (string.IsNullOrWhiteSpace(correlationId))
                    correlationId = Guid.NewGuid().ToString();

                var result = await _service.RecordPaymentAsync(expenseHeaderId, request, GetCurrentUserId(), correlationId, cancellationToken);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }
    }
}
