namespace TexasAccountsPortal.Infrastructure.Options
{
    public class HrPortalOptions
    {
        public const string SectionName = "HrPortal";

        public string BaseUrl { get; set; } = "http://localhost:5030";
        public string SyncKey { get; set; } = "730f173df8e40c2284961c1b7e1333610f4158e2a2954fc3c2cfd908b43ffb5b";
    }
}
