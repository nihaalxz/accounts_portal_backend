using System.Collections.Generic;

namespace TexasAccountsPortal.Contracts.Staff
{
    public record CreateAccountsStaffRequest(
        string Name,
        string Email,
        string Password,
        string Role
    );

    public record CreateSalesStaffRequest(
        string Name,
        string Email,
        string Password,
        string Role
    );

    public record CreateOperationalStaffRequest(
        string Name,
        string Email,
        string Password,
        string Role,
        List<string>? Permissions
    );

    public record UpdateOperationalPermissionsRequest(
        string Name,
        string Email,
        string UserType,
        List<string>? Permissions
    );

    public record UpdateStaffEmailRequest(
        string NewEmail
    );

    public record CreateHrStaffRequest(
        string Name,
        string Email,
        string Password,
        string Role
    );

    public record UpdateHrStaffRoleRequest(
        string Role
    );

    public record UpdateHrStaffStatusRequest(
        bool IsActive
    );

    public record UpdateStaffStatusRequest(
        bool IsActive
    );

    public record UpdateStaffPasswordRequest(
        string NewPassword
    );

    public record CreateOtherStaffRequest(
        string Name,
        string? Email,
        string Role
    );

    public record UpdateOtherStaffRoleRequest(
        string Role
    );
}
