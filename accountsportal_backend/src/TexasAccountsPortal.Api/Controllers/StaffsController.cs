using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Staff;
using TexasAccountsPortal.Domain.Entities;

namespace TexasAccountsPortal.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class StaffsController : ApiControllerBase
    {
        private readonly IAccountsDbContext _dbContext;
        private readonly ISalesPortalClient _salesPortalClient;
        private readonly IOperationalPortalClient _operationalPortalClient;
        private readonly IPasswordHasher _passwordHasher;
        private readonly IHrPortalClient? _hrPortalClient;

        public StaffsController(
            IAccountsDbContext dbContext,
            ISalesPortalClient salesPortalClient,
            IOperationalPortalClient operationalPortalClient,
            IPasswordHasher passwordHasher,
            IHrPortalClient? hrPortalClient = null)
        {
            _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            _salesPortalClient = salesPortalClient ?? throw new ArgumentNullException(nameof(salesPortalClient));
            _operationalPortalClient = operationalPortalClient ?? throw new ArgumentNullException(nameof(operationalPortalClient));
            _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
            _hrPortalClient = hrPortalClient;
        }

        /// <summary>
        /// GET /api/staffs/accounts
        /// Returns all staff members from the Accounts Portal database.
        /// </summary>
        [HttpGet("accounts")]
        public async Task<ActionResult<IEnumerable<StaffUserResponse>>> GetAccountsStaff(CancellationToken ct = default)
        {
            var users = await _dbContext.Users
                .AsNoTracking()
                .OrderByDescending(u => u.CreatedAt)
                .Select(u => new StaffUserResponse(
                    u.Id,
                    u.Name,
                    u.Email,
                    u.UserType ?? "Accounts",
                    u.IsActive,
                    null, // Skip loading heavy ProfilePicture base64 blobs in list query
                    u.LastLoginAt,
                    u.LastLoginIp,
                    u.CreatedAt,
                    u.UpdatedAt,
                    new List<string>(),
                    0m,
                    0m
                ))
                .ToListAsync(ct);

            return Ok(users);
        }

        /// <summary>
        /// GET /api/staffs/sales
        /// Returns all staff members from the Sales Portal service.
        /// </summary>
        [HttpGet("sales")]
        public async Task<ActionResult<IEnumerable<StaffUserResponse>>> GetSalesStaff(CancellationToken ct = default)
        {
            var salesUsers = await _salesPortalClient.GetSalesUsersAsync(ct);

            var result = (salesUsers ?? Enumerable.Empty<SalesUserResponse>())
                .Select(u => new StaffUserResponse(
                    u.Id,
                    u.Name,
                    u.Email,
                    u.UserType ?? "Salesman",
                    u.IsActive,
                    null,
                    u.LastLoginAt,
                    u.LastLoginIp,
                    u.CreatedAt,
                    u.UpdatedAt,
                    new List<string>(),
                    u.MonthlyTarget,
                    u.ProfitTarget
                ));

            return Ok(result);
        }

        public record UpdateSalesmanTargetRequest(decimal MonthlyTarget, decimal ProfitTarget);

        /// <summary>
        /// PUT /api/staffs/sales/{id}/targets
        /// Updates monthly sales volume & profit target for a salesman in Sales Portal.
        /// </summary>
        [HttpPut("sales/{id:long}/targets")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateSalesmanTargets(
            [FromRoute] long id,
            [FromBody] UpdateSalesmanTargetRequest request,
            CancellationToken ct = default)
        {
            await _salesPortalClient.UpdateSalesUserTargetsAsync(id, request.MonthlyTarget, request.ProfitTarget, ct);
            return Ok(new { Message = "Salesman targets updated successfully." });
        }

        /// <summary>
        /// GET /api/staffs/operational
        /// Returns all staff members from the Operational Portal service.
        /// </summary>
        [HttpGet("operational")]
        public async Task<ActionResult<IEnumerable<StaffUserResponse>>> GetOperationalStaff(CancellationToken ct = default)
        {
            var opsUsers = await _operationalPortalClient.GetOperationalUsersAsync(ct);

            var result = (opsUsers ?? Enumerable.Empty<OperationalUserResponse>())
                .Select(u => new StaffUserResponse(
                    u.Id,
                    u.Name,
                    u.Email,
                    u.UserType ?? "Operations",
                    u.IsActive,
                    null,
                    u.LastLoginAt,
                    u.LastLoginIp,
                    u.CreatedAt,
                    u.UpdatedAt,
                    u.Permissions ?? new List<string>(),
                    0m,
                    0m
                ));

            return Ok(result);
        }

        /// <summary>
        /// GET /api/staffs/workload-limits
        /// Returns workload capacity limits configured in the Operational Portal.
        /// </summary>
        [HttpGet("workload-limits")]
        public async Task<ActionResult<IEnumerable<WorkloadLimitResponse>>> GetWorkloadLimits(CancellationToken ct = default)
        {
            var limits = await _operationalPortalClient.GetWorkloadLimitsAsync(ct);
            return Ok(limits);
        }

        /// <summary>
        /// PUT /api/staffs/workload-limits
        /// Updates workload capacity limits in the Operational Portal.
        /// </summary>
        [HttpPut("workload-limits")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateWorkloadLimits([FromBody] UpdateWorkloadLimitsBatchRequest request, CancellationToken ct = default)
        {
            await _operationalPortalClient.UpdateWorkloadLimitsAsync(request, ct);
            return Ok(new { Message = "Workload capacity limits updated successfully." });
        }

        /// <summary>
        /// POST /api/staffs/accounts
        /// Provisions a new staff member into the Accounts Portal database.
        /// Roles supported: "master_accountant" / "Master Accountant" and "Accounts" / "Accountant".
        /// </summary>
        [HttpPost("accounts")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<StaffUserResponse>> CreateAccountsStaff(
            [FromBody] CreateAccountsStaffRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new { Message = "Name, email, and password are required." });
            }

            var emailLower = request.Email.Trim().ToLowerInvariant();
            var existing = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == emailLower, ct);
            if (existing != null)
            {
                return Conflict(new { Message = $"Accounts user with email '{request.Email}' already exists." });
            }

            var normalizedRole = request.Role?.ToLowerInvariant().Replace(" ", "_");
            string userType = (normalizedRole == "master_accountant" || normalizedRole == "masteraccountant")
                ? "master_accountant"
                : "Accounts";

            var newUser = new AccountsUser
            {
                Name = request.Name.Trim(),
                Email = emailLower,
                PasswordHash = _passwordHasher.HashPassword(request.Password),
                UserType = userType,
                PortalPermissions = (userType == "master_accountant")
                    ? new List<string> { "all", "manage_banks", "manage_accounts", "post_transactions", "approve_transactions" }
                    : new List<string> { "post_transactions" },
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _dbContext.Add(newUser);
            await _dbContext.SaveChangesAsync(ct);

            var response = new StaffUserResponse(
                newUser.Id,
                newUser.Name,
                newUser.Email,
                newUser.UserType,
                newUser.IsActive,
                newUser.ProfilePicture,
                newUser.LastLoginAt,
                newUser.LastLoginIp,
                newUser.CreatedAt,
                newUser.UpdatedAt,
                new List<string>(),
                0m,
                0m
            );

            return Ok(response);
        }

        /// <summary>
        /// POST /api/staffs/sales
        /// Provisions a new staff member into the Sales Portal.
        /// </summary>
        [HttpPost("sales")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> CreateSalesStaff(
            [FromBody] CreateSalesStaffRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new { Message = "Name, email, and password are required." });
            }

            var role = string.IsNullOrWhiteSpace(request.Role) ? "Salesman" : request.Role;
            await _salesPortalClient.SyncUserAsync(request.Name.Trim(), request.Email.Trim(), request.Password, role, isActive: true, ct);

            return Ok(new { Message = "Sales staff created successfully." });
        }

        /// <summary>
        /// POST /api/staffs/operational
        /// Provisions a new staff member into the Operational Portal with section permissions.
        /// </summary>
        [HttpPost("operational")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> CreateOperationalStaff(
            [FromBody] CreateOperationalStaffRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new { Message = "Name, email, and password are required." });
            }

            var role = string.IsNullOrWhiteSpace(request.Role) ? "Operations" : request.Role;
            var permissions = request.Permissions ?? new List<string>();

            await _operationalPortalClient.SyncStaffAsync(request.Name.Trim(), request.Email.Trim(), request.Password, role, permissions, isActive: true, ct);

            return Ok(new { Message = "Operational staff created successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/operational/permissions
        /// Updates section access permissions for an Operational Portal staff member.
        /// </summary>
        [HttpPut("operational/permissions")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateOperationalPermissions(
            [FromBody] UpdateOperationalPermissionsRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Name))
            {
                return BadRequest(new { Message = "Email and Name are required." });
            }

            var role = string.IsNullOrWhiteSpace(request.UserType) ? "Operations" : request.UserType;
            var permissions = request.Permissions ?? new List<string>();

            await _operationalPortalClient.SyncStaffAsync(request.Name.Trim(), request.Email.Trim(), password: null, role, permissions, isActive: true, ct);

            return Ok(new { Message = "Operational staff permissions updated successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/accounts/{id}/email
        /// Updates the email address for an Accounts Portal staff user.
        /// </summary>
        [HttpPut("accounts/{id:long}/email")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateAccountsStaffEmail(
            [FromRoute] long id,
            [FromBody] UpdateStaffEmailRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.NewEmail))
            {
                return BadRequest(new { Message = "New email address is required." });
            }

            var cleanEmail = request.NewEmail.Trim().ToLowerInvariant();
            var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user == null) return NotFound(new { Message = "Accounts staff user not found." });

            var existing = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == cleanEmail && u.Id != id, ct);
            if (existing != null)
            {
                return Conflict(new { Message = $"Accounts staff user with email '{request.NewEmail}' already exists." });
            }

            user.Email = cleanEmail;
            user.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(ct);

            return Ok(new { Message = "Accounts staff email updated successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/sales/{id}/email
        /// Updates the email address for a Sales Portal staff user.
        /// </summary>
        [HttpPut("sales/{id:long}/email")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateSalesStaffEmail(
            [FromRoute] long id,
            [FromBody] UpdateStaffEmailRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.NewEmail))
            {
                return BadRequest(new { Message = "New email address is required." });
            }

            await _salesPortalClient.UpdateSalesUserEmailAsync(id, request.NewEmail.Trim(), ct);
            return Ok(new { Message = "Sales staff email updated successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/operational/{id}/email
        /// Updates the email address for an Operational Portal staff user.
        /// </summary>
        [HttpPut("operational/{id:long}/email")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateOperationalStaffEmail(
            [FromRoute] long id,
            [FromBody] UpdateStaffEmailRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.NewEmail))
            {
                return BadRequest(new { Message = "New email address is required." });
            }

            await _operationalPortalClient.UpdateOperationalUserEmailAsync(id, request.NewEmail.Trim(), ct);
            return Ok(new { Message = "Operational staff email updated successfully." });
        }

        /// <summary>
        /// GET /api/staffs/hr
        /// Returns all staff members from the HR Portal service.
        /// </summary>
        [HttpGet("hr")]
        public async Task<ActionResult<IEnumerable<StaffUserResponse>>> GetHrStaff(CancellationToken ct = default)
        {
            if (_hrPortalClient == null)
                return StatusCode(503, new { Message = "HR Portal integration is not configured." });

            var hrUsers = await _hrPortalClient.GetHrUsersAsync(ct);

            var result = (hrUsers ?? Enumerable.Empty<HrUserResponse>())
                .Select(u => new StaffUserResponse(
                    u.Id,
                    u.Name,
                    u.Email,
                    u.Role ?? "hr_manager",
                    u.IsActive,
                    null,
                    u.LastLoginAt,
                    u.LastLoginIp,
                    u.CreatedAt,
                    u.UpdatedAt,
                    new List<string>(),
                    0m,
                    0m
                ));

            return Ok(result);
        }

        /// <summary>
        /// POST /api/staffs/hr
        /// Provisions a new staff member into the HR Portal.
        /// </summary>
        [HttpPost("hr")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> CreateHrStaff(
            [FromBody] CreateHrStaffRequest request,
            CancellationToken ct = default)
        {
            if (_hrPortalClient == null)
                return StatusCode(503, new { Message = "HR Portal integration is not configured." });

            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new { Message = "Name, email, and password are required." });
            }

            var role = string.IsNullOrWhiteSpace(request.Role) ? "hr_manager" : request.Role.Trim();
            await _hrPortalClient.SyncHrStaffAsync(request.Name.Trim(), request.Email.Trim(), request.Password, role, isActive: true, ct);

            return Ok(new { Message = "HR staff user created successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/hr/{id}/status
        /// Updates active status for an HR Portal user.
        /// </summary>
        [HttpPut("hr/{id:long}/status")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateHrStaffStatus(
            [FromRoute] long id,
            [FromBody] UpdateHrStaffStatusRequest request,
            CancellationToken ct = default)
        {
            if (_hrPortalClient == null)
                return StatusCode(503, new { Message = "HR Portal integration is not configured." });

            await _hrPortalClient.UpdateHrUserStatusAsync(id, request.IsActive, ct);
            return Ok(new { Message = "HR staff status updated successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/hr/{id}/role
        /// Updates role for an HR Portal user.
        /// </summary>
        [HttpPut("hr/{id:long}/role")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateHrStaffRole(
            [FromRoute] long id,
            [FromBody] UpdateHrStaffRoleRequest request,
            CancellationToken ct = default)
        {
            if (_hrPortalClient == null)
                return StatusCode(503, new { Message = "HR Portal integration is not configured." });

            if (string.IsNullOrWhiteSpace(request.Role))
                return BadRequest(new { Message = "Role is required." });

            await _hrPortalClient.UpdateHrUserRoleAsync(id, request.Role.Trim(), ct);
            return Ok(new { Message = "HR staff role updated successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/hr/{id}/email
        /// Updates email address for an HR Portal user.
        /// </summary>
        [HttpPut("hr/{id:long}/email")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateHrStaffEmail(
            [FromRoute] long id,
            [FromBody] UpdateStaffEmailRequest request,
            CancellationToken ct = default)
        {
            if (_hrPortalClient == null)
                return StatusCode(503, new { Message = "HR Portal integration is not configured." });

            if (string.IsNullOrWhiteSpace(request.NewEmail))
                return BadRequest(new { Message = "New email address is required." });

            await _hrPortalClient.UpdateHrUserEmailAsync(id, request.NewEmail.Trim(), ct);
            return Ok(new { Message = "HR staff email updated successfully." });
        }

        /// <summary>
        /// PUT /api/staffs/accounts/{id}/status
        /// Activates or deactivates an Accounts Portal staff user and revokes active refresh tokens on deactivation.
        /// </summary>
        [HttpPut("accounts/{id:long}/status")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateAccountsStaffStatus(
            [FromRoute] long id,
            [FromBody] UpdateStaffStatusRequest request,
            CancellationToken ct = default)
        {
            var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user == null)
                return NotFound(new { Message = "Accounts staff user not found." });

            var currentUserId = GetCurrentUserId();
            if (!request.IsActive && currentUserId == id)
                return BadRequest(new { Message = "You cannot deactivate your own account." });

            if (!request.IsActive && user.IsMasterAccountant())
            {
                var otherActiveMasters = await _dbContext.Users
                    .AsNoTracking()
                    .CountAsync(u => u.Id != id && u.IsActive &&
                        (u.UserType == "master_accountant" || u.UserType == "Master Accountant" || u.UserType == "MasterAccountant"), ct);

                if (otherActiveMasters == 0)
                    return BadRequest(new { Message = "Cannot deactivate the last active Master Accountant." });
            }

            user.IsActive = request.IsActive;
            user.UpdatedAt = DateTime.UtcNow;

            if (!request.IsActive)
            {
                await RevokeAccountsUserRefreshTokensAsync(id, ct);
            }

            await _dbContext.SaveChangesAsync(ct);

            return Ok(new
            {
                Message = $"Accounts staff user '{user.Name}' {(user.IsActive ? "activated" : "deactivated")} successfully.",
                IsActive = user.IsActive
            });
        }

        /// <summary>
        /// PUT /api/staffs/accounts/{id}/password
        /// Resets the password for an Accounts Portal staff user and revokes existing refresh tokens.
        /// </summary>
        [HttpPut("accounts/{id:long}/password")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> ResetAccountsStaffPassword(
            [FromRoute] long id,
            [FromBody] UpdateStaffPasswordRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < 6)
                return BadRequest(new { Message = "Password must be at least 6 characters long." });

            var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user == null)
                return NotFound(new { Message = "Accounts staff user not found." });

            user.PasswordHash = _passwordHasher.HashPassword(request.NewPassword.Trim());
            user.UpdatedAt = DateTime.UtcNow;
            await RevokeAccountsUserRefreshTokensAsync(id, ct);
            await _dbContext.SaveChangesAsync(ct);

            return Ok(new { Message = $"Password updated successfully for '{user.Name}'." });
        }

        /// <summary>
        /// PUT /api/staffs/sales/{id}/status
        /// Activates or deactivates a Sales Portal staff user.
        /// </summary>
        [HttpPut("sales/{id:long}/status")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateSalesStaffStatus(
            [FromRoute] long id,
            [FromBody] UpdateStaffStatusRequest request,
            CancellationToken ct = default)
        {
            try
            {
                await _salesPortalClient.ToggleSalesUserStatusAsync(id, request.IsActive, ct);
                return Ok(new
                {
                    Message = $"Sales staff user {(request.IsActive ? "activated" : "deactivated")} successfully.",
                    IsActive = request.IsActive
                });
            }
            catch (HttpRequestException ex)
            {
                return StatusCode((int)(ex.StatusCode ?? HttpStatusCode.BadGateway), new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/staffs/sales/{id}/password
        /// Resets the password for a Sales Portal staff user.
        /// </summary>
        [HttpPut("sales/{id:long}/password")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> ResetSalesStaffPassword(
            [FromRoute] long id,
            [FromBody] UpdateStaffPasswordRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < 6)
                return BadRequest(new { Message = "Password must be at least 6 characters long." });

            try
            {
                await _salesPortalClient.ResetSalesUserPasswordAsync(id, request.NewPassword.Trim(), ct);
                return Ok(new { Message = "Sales staff password updated successfully." });
            }
            catch (HttpRequestException ex)
            {
                return StatusCode((int)(ex.StatusCode ?? HttpStatusCode.BadGateway), new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/staffs/operational/{id}/status
        /// Activates or deactivates an Operational Portal staff user.
        /// </summary>
        [HttpPut("operational/{id:long}/status")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateOperationalStaffStatus(
            [FromRoute] long id,
            [FromBody] UpdateStaffStatusRequest request,
            CancellationToken ct = default)
        {
            try
            {
                await _operationalPortalClient.ToggleOperationalUserStatusAsync(id, request.IsActive, ct);
                return Ok(new
                {
                    Message = $"Operational staff user {(request.IsActive ? "activated" : "deactivated")} successfully.",
                    IsActive = request.IsActive
                });
            }
            catch (HttpRequestException ex)
            {
                return StatusCode((int)(ex.StatusCode ?? HttpStatusCode.BadGateway), new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/staffs/operational/{id}/password
        /// Resets the password for an Operational Portal staff user.
        /// </summary>
        [HttpPut("operational/{id:long}/password")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> ResetOperationalStaffPassword(
            [FromRoute] long id,
            [FromBody] UpdateStaffPasswordRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < 6)
                return BadRequest(new { Message = "Password must be at least 6 characters long." });

            try
            {
                await _operationalPortalClient.ResetOperationalUserPasswordAsync(id, request.NewPassword.Trim(), ct);
                return Ok(new { Message = "Operational staff password updated successfully." });
            }
            catch (HttpRequestException ex)
            {
                return StatusCode((int)(ex.StatusCode ?? HttpStatusCode.BadGateway), new { Message = ex.Message });
            }
        }

        /// <summary>
        /// PUT /api/staffs/hr/{id}/password
        /// Resets the password for an HR Portal user.
        /// </summary>
        [HttpPut("hr/{id:long}/password")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> ResetHrStaffPassword(
            [FromRoute] long id,
            [FromBody] UpdateStaffPasswordRequest request,
            CancellationToken ct = default)
        {
            if (_hrPortalClient == null)
                return StatusCode(503, new { Message = "HR Portal integration is not configured." });

            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < 6)
                return BadRequest(new { Message = "Password must be at least 6 characters long." });

            await _hrPortalClient.UpdateHrUserPasswordAsync(id, request.NewPassword.Trim(), ct);
            return Ok(new { Message = "HR staff password updated successfully." });
        }

        /// <summary>
        /// GET /api/staffs/other
        /// Returns all non-portal staff members (e.g. Software Developer, Company Admin, Dummy Staff).
        /// </summary>
        [HttpGet("other")]
        public async Task<ActionResult<IEnumerable<StaffUserResponse>>> GetOtherStaff(CancellationToken ct = default)
        {
            var list = await _dbContext.OtherStaffs
                .AsNoTracking()
                .OrderByDescending(u => u.CreatedAt)
                .Select(u => new StaffUserResponse(
                    u.Id,
                    u.Name,
                    u.Email ?? string.Empty,
                    string.IsNullOrWhiteSpace(u.Role) ? "Other Staff" : u.Role,
                    u.IsActive,
                    null,
                    null,
                    null,
                    u.CreatedAt,
                    u.UpdatedAt,
                    new List<string>(),
                    0m,
                    0m
                ))
                .ToListAsync(ct);

            return Ok(list);
        }

        /// <summary>
        /// POST /api/staffs/other
        /// Creates a non-portal staff member (directory &amp; payroll only; no portal login).
        /// </summary>
        [HttpPost("other")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<ActionResult<StaffUserResponse>> CreateOtherStaff(
            [FromBody] CreateOtherStaffRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return BadRequest(new { Message = "Name is required." });
            }

            if (string.IsNullOrWhiteSpace(request.Role))
            {
                return BadRequest(new { Message = "Role / designation is required." });
            }

            string? emailLower = string.IsNullOrWhiteSpace(request.Email)
                ? null
                : request.Email.Trim().ToLowerInvariant();

            if (emailLower != null)
            {
                var duplicate = await _dbContext.OtherStaffs
                    .AsNoTracking()
                    .AnyAsync(u => u.Email != null && u.Email.ToLower() == emailLower, ct);
                if (duplicate)
                {
                    return Conflict(new { Message = $"Other staff member with email '{request.Email!.Trim()}' already exists." });
                }
            }

            var staff = new OtherStaff
            {
                Name = request.Name.Trim(),
                Email = emailLower,
                Role = request.Role.Trim(),
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _dbContext.Add(staff);
            await _dbContext.SaveChangesAsync(ct);

            return Ok(new StaffUserResponse(
                staff.Id,
                staff.Name,
                staff.Email ?? string.Empty,
                staff.Role,
                staff.IsActive,
                null,
                null,
                null,
                staff.CreatedAt,
                staff.UpdatedAt,
                new List<string>(),
                0m,
                0m
            ));
        }

        /// <summary>
        /// PUT /api/staffs/other/{id}/email
        /// Updates or clears the optional email address for an Other Staff member.
        /// </summary>
        [HttpPut("other/{id:long}/email")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateOtherStaffEmail(
            [FromRoute] long id,
            [FromBody] UpdateStaffEmailRequest request,
            CancellationToken ct = default)
        {
            var staff = await _dbContext.OtherStaffs.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (staff == null)
            {
                return NotFound(new { Message = "Other staff member not found." });
            }

            string? cleanEmail = string.IsNullOrWhiteSpace(request.NewEmail)
                ? null
                : request.NewEmail.Trim().ToLowerInvariant();

            if (cleanEmail != null)
            {
                var duplicate = await _dbContext.OtherStaffs
                    .AsNoTracking()
                    .AnyAsync(u => u.Id != id && u.Email != null && u.Email.ToLower() == cleanEmail, ct);
                if (duplicate)
                {
                    return Conflict(new { Message = $"Email '{cleanEmail}' is already assigned to another staff member." });
                }
            }

            staff.Email = cleanEmail;
            staff.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(ct);

            return Ok(new { Message = $"Email updated for '{staff.Name}'." });
        }

        /// <summary>
        /// PUT /api/staffs/other/{id}/role
        /// Updates the role / designation for an Other Staff member.
        /// </summary>
        [HttpPut("other/{id:long}/role")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateOtherStaffRole(
            [FromRoute] long id,
            [FromBody] UpdateOtherStaffRoleRequest request,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Role))
            {
                return BadRequest(new { Message = "Role / designation is required." });
            }

            var staff = await _dbContext.OtherStaffs.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (staff == null)
            {
                return NotFound(new { Message = "Other staff member not found." });
            }

            staff.Role = request.Role.Trim();
            staff.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(ct);

            return Ok(new { Message = $"Role updated to '{staff.Role}' for '{staff.Name}'." });
        }

        /// <summary>
        /// PUT /api/staffs/other/{id}/status
        /// Activates or deactivates an Other Staff member.
        /// </summary>
        [HttpPut("other/{id:long}/status")]
        [Authorize(Policy = "RequireMasterAccountant")]
        public async Task<IActionResult> UpdateOtherStaffStatus(
            [FromRoute] long id,
            [FromBody] UpdateStaffStatusRequest request,
            CancellationToken ct = default)
        {
            var staff = await _dbContext.OtherStaffs.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (staff == null)
            {
                return NotFound(new { Message = "Other staff member not found." });
            }

            staff.IsActive = request.IsActive;
            staff.UpdatedAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(ct);

            return Ok(new
            {
                Message = $"Other staff member '{staff.Name}' {(staff.IsActive ? "activated" : "deactivated")} successfully.",
                IsActive = staff.IsActive
            });
        }

        private async Task RevokeAccountsUserRefreshTokensAsync(long userId, CancellationToken ct)
        {
            var activeTokens = await _dbContext.RefreshTokens
                .Where(r => r.UserId == userId && !r.RevokedAt.HasValue)
                .ToListAsync(ct);

            foreach (var token in activeTokens)
            {
                token.Revoke();
            }
        }
    }
}
