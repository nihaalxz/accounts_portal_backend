using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.HeadDiscounts;

namespace TexasAccountsPortal.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/head-discounts")]
    public class HeadDiscountsController : ApiControllerBase
    {
        private readonly IHeadDiscountService _headDiscountService;

        public HeadDiscountsController(IHeadDiscountService headDiscountService)
        {
            _headDiscountService = headDiscountService ?? throw new ArgumentNullException(nameof(headDiscountService));
        }

        [HttpGet]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<IEnumerable<HeadDiscountResponse>>> GetList(
            [FromQuery] string? status = null,
            [FromQuery] string? recipientType = null,
            [FromQuery] DateTime? startDate = null,
            [FromQuery] DateTime? endDate = null,
            [FromQuery] int? page = null,
            [FromQuery] int? pageSize = null,
            CancellationToken ct = default)
        {
            var items = await _headDiscountService.GetListAsync(
                status, recipientType, startDate, endDate, page, pageSize, ct);
            return Ok(items);
        }

        [HttpGet("{id:long}")]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<HeadDiscountResponse>> GetById(long id, CancellationToken ct = default)
        {
            var item = await _headDiscountService.GetByIdAsync(id, ct);
            if (item == null)
                return NotFound(new { Message = $"Head discount #{id} not found." });

            return Ok(item);
        }

        [HttpPost]
        [Authorize(Policy = "RequireAccountant")]
        public async Task<ActionResult<HeadDiscountResponse>> Create(
            [FromBody] CreateHeadDiscountRequest request,
            CancellationToken ct = default)
        {
            var idempotencyKey = Request.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                idempotencyKey = null;
            try
            {
                var created = await _headDiscountService.CreateAsync(request, GetCurrentUserId(), idempotencyKey, ct);
                return Ok(created);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { Message = ex.Message });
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

        [HttpPost("{id:long}/approve")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<HeadDiscountResponse>> Approve(long id, CancellationToken ct = default)
        {
            var idempotencyKey = Request.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                idempotencyKey = null;
            var rowVersion = Request.Headers["Row-Version"].ToString();
            try
            {
                var approved = await _headDiscountService.ApproveAsync(id, GetCurrentUserId(), idempotencyKey, rowVersion, ct);
                return Ok(approved);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { Message = ex.Message });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                return Conflict(new { Message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { Message = ex.Message });
            }
        }

        [HttpPost("{id:long}/reject")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<HeadDiscountResponse>> Reject(
            long id,
            [FromBody] RejectHeadDiscountRequest? request = null,
            CancellationToken ct = default)
        {
            try
            {
                var rejected = await _headDiscountService.RejectAsync(id, GetCurrentUserId(), request?.Reason, ct);
                return Ok(rejected);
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
