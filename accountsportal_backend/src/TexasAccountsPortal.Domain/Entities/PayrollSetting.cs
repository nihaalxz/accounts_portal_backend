using System;

namespace TexasAccountsPortal.Domain.Entities
{
    public class PayrollSetting
    {
        public long Id { get; set; }
        public bool AutoAccrualEnabled { get; set; } = true;
        public bool UseLastDayOfMonth { get; set; } = true;
        public int AccrualDayOfMonth { get; set; } = 31;
        public int AccrualHourAst { get; set; } = 23;
        public long UpdatedBy { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
