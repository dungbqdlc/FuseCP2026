namespace OpenHost.Panel.Domain;

/// <summary>Quota keys, modelled on SolidCP's quota list but trimmed to what the MVP provisions.</summary>
public static class Quotas
{
    public const string WebSites = "web.sites";
    public const string WebDomains = "web.domains";
    public const string MySqlDatabases = "db.mysql.databases";
    public const string MsSqlDatabases = "db.mssql.databases";
    public const string DnsZones = "dns.zones";
    public const string FtpAccounts = "ftp.accounts";
    public const string MailAccounts = "mail.accounts";
    public const string DiskMb = "disk.mb";
    public const string BandwidthMb = "bandwidth.mb";

    public const long Unlimited = -1;

    public static readonly IReadOnlyList<string> All =
        [WebSites, WebDomains, MySqlDatabases, MsSqlDatabases, DnsZones, FtpAccounts, MailAccounts, DiskMb, BandwidthMb];

    /// <summary>Quotas counted by number of service items (the rest are measured sizes).</summary>
    public static readonly IReadOnlySet<string> Countable =
        new HashSet<string> { WebSites, WebDomains, MySqlDatabases, MsSqlDatabases, DnsZones, FtpAccounts, MailAccounts };

    public static bool IsKnown(string key) => All.Contains(key);

    /// <summary>True when one more item fits under <paramref name="limit"/>.</summary>
    public static bool Allows(long limit, long used) => limit == Unlimited || used < limit;
}
