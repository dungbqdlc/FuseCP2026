using OpenHost.Contracts;

namespace OpenHost.Panel.Domain;

/// <summary>
/// Services a plan can place on different servers (SolidCP-style roles). "web" covers websites, SSL and FTP,
/// because FTP must reach the website files. The plan's main server is used for any kind it does not list.
/// </summary>
public static class ServiceKinds
{
    public const string Web = "web";
    public const string MySql = "mysql";
    public const string MsSql = "mssql";
    public const string Dns = "dns";

    public static readonly string[] All = [Web, MySql, MsSql, Dns];

    public static bool IsKnown(string kind) => All.Contains(kind);

    /// <summary>The job type a server must offer to take this role.</summary>
    public static string RequiredJob(string kind) => kind switch
    {
        Web => JobTypes.WebSiteApply,
        MySql => JobTypes.DbMySqlCreate,
        MsSql => JobTypes.DbMsSqlCreate,
        Dns => JobTypes.DnsZoneApply,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Which role's server runs a given job type.</summary>
    public static string OfJob(string jobType) =>
        jobType.StartsWith("db.mysql.") ? MySql
        : jobType.StartsWith("db.mssql.") ? MsSql
        : jobType.StartsWith("dns.") ? Dns
        : Web;

    /// <summary>Roles a server can take, from the capabilities its agent reported.</summary>
    public static string[] RolesOf(string? capabilities)
    {
        var caps = (capabilities ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        return All.Where(k => caps.Contains(RequiredJob(k))).ToArray();
    }
}
