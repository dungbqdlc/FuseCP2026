namespace OpenHost.Contracts;

/// <summary>Job types understood by agents. Payload records live in <see cref="Payloads"/>.</summary>
public static class JobTypes
{
    public const string SystemPing = "system.ping";
    public const string SystemInfo = "system.info";

    public const string WebSiteApply = "web.site.apply";
    public const string WebSiteDelete = "web.site.delete";
    public const string WebSslIssue = "web.ssl.issue";

    public const string DbMySqlCreate = "db.mysql.create";
    public const string DbMySqlDelete = "db.mysql.delete";
    public const string DbMySqlPassword = "db.mysql.password";

    public const string DbMsSqlCreate = "db.mssql.create";
    public const string DbMsSqlDelete = "db.mssql.delete";
    public const string DbMsSqlPassword = "db.mssql.password";

    public const string DnsZoneApply = "dns.zone.apply";
    public const string DnsZoneDelete = "dns.zone.delete";

    public const string FtpAccountApply = "ftp.account.apply";
    public const string FtpAccountDelete = "ftp.account.delete";
}

public static class AgentOs
{
    public const string Linux = "linux";
    public const string Windows = "windows";
}
