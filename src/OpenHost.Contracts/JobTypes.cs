namespace OpenHost.Contracts;

/// <summary>Job types understood by agents. Payload records live in <see cref="Payloads"/>.</summary>
public static class JobTypes
{
    public const string SystemPing = "system.ping";
    public const string SystemInfo = "system.info";
    /// <summary>Linux: installed / running / available nginx version (admin only).</summary>
    public const string SystemNginxCheck = "system.nginx.check";
    /// <summary>Linux: upgrade nginx and its modules from the OS repositories, test config, restart (admin only).</summary>
    public const string SystemNginxUpgrade = "system.nginx.upgrade";
    /// <summary>Server-wide service settings (nginx/IIS, PHP, FTP, DB) and providers.json (admin only).</summary>
    public const string SystemConfigGet = "system.config.get";
    /// <summary>Changes service settings and/or providers.json; tests, reloads/restarts the services (admin only).</summary>
    public const string SystemConfigSet = "system.config.set";
    /// <summary>Replaces the agent binary with the panel's, restarts it and rolls back if it does not reconnect (admin only).</summary>
    public const string AgentUpdate = "agent.update";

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

/// <summary>Capability strings agents report besides job types.</summary>
public static class Capabilities
{
    /// <summary>The web server can run a WAF (ModSecurity) per site.</summary>
    public const string Waf = "waf";
    /// <summary>The web server can redirect HTTP to HTTPS (nginx always; IIS with URL Rewrite).</summary>
    public const string HttpsRedirect = "web.https.redirect";
    public static string Php(string version) => $"php:{version}";
}

/// <summary>Web application firewall mode of a website.</summary>
public static class WafModes
{
    public const string Off = "off";
    /// <summary>Rules run and log matches, nothing is blocked (use to tune before blocking).</summary>
    public const string Detect = "detect";
    /// <summary>Matching requests are blocked with 403.</summary>
    public const string On = "on";
    public static readonly string[] All = [Off, Detect, On];
    public static bool IsValid(string? m) => m is not null && All.Contains(m);
}

public static class AgentOs
{
    public const string Linux = "linux";
    public const string Windows = "windows";
}

/// <summary>Version strings "major.minor.patch[-suffix]"; a suffix sorts before the plain release (0.2.0-dev.1 &lt; 0.2.0).</summary>
public static class AgentVersions
{
    /// <returns>&lt;0 when a is older than b, 0 when equal, &gt;0 when newer. Unparsable versions sort as oldest.</returns>
    public static int Compare(string? a, string? b)
    {
        var (na, sa) = Parse(a);
        var (nb, sb) = Parse(b);
        for (var i = 0; i < 3; i++)
            if (na[i] != nb[i]) return na[i].CompareTo(nb[i]);
        if (sa == sb) return 0;
        if (sa is null) return 1;
        if (sb is null) return -1;
        return string.CompareOrdinal(sa, sb);
    }

    public static bool IsOlder(string? current, string? latest) => latest is not null && Compare(current, latest) < 0;

    private static (long[] Numbers, string? Suffix) Parse(string? v)
    {
        var n = new long[] { -1, -1, -1 };
        if (string.IsNullOrWhiteSpace(v)) return (n, null);
        v = v.Split('+')[0];
        var dash = v.IndexOf('-');
        var core = dash < 0 ? v : v[..dash];
        var suffix = dash < 0 ? null : v[(dash + 1)..];
        var parts = core.Split('.');
        for (var i = 0; i < 3; i++) n[i] = i < parts.Length && long.TryParse(parts[i], out var x) ? x : 0;
        return (n, suffix);
    }
}
