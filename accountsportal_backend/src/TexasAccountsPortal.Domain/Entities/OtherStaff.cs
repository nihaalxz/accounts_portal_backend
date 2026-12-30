using System;

namespace TexasAccountsPortal.Domain.Entities
{
    /// <summary>
    /// Represents non-portal staff members (e.g. Software Developer, Company Admin, Dummy Staff)
    /// managed in Staff Management &amp; Payroll without Accounts Portal login credentials.
    /// </summary>
    public class OtherStaff
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string Role { get; set; } = "Other Staff";
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
