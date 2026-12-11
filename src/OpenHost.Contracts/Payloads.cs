using System.Text.Json;

namespace OpenHost.Contracts.Payloads;

// Job payloads shared by panel and agent. Every job is idempotent: "apply" means
// "make the server match this", so re-sending a job after a lost connection is safe.

/// <param name="SiteId">Stable id from the panel; names config files, pools and logs.</param>
/// <param name="SystemUser">OS account that owns the files and runs PHP for this package.</param>
/// <param name="Domains">First entry is the primary domain.</param>
/// <param name="PhpVersion">e.g. "8.3"; null serves static files only.</param>
/// <param name="Waf">See <see cref="WafModes"/>; null means off.</param>
public sealed record WebSiteApply(string SiteId, string SystemUser, string[] Domains, string? PhpVersion, bool Enabled, bool Tls, bool ForceHttps, string? Waf = null);

public sealed record WebSiteDelete(string SiteId, string SystemUser, string PrimaryDomain, bool RemoveFiles);

public sealed record WebSslIssue(string SiteId, string SystemUser, string[] Domains, string? PhpVersion, bool ForceHttps, string? Waf = null);

// Database payloads, shared by db.mysql.* and db.mssql.* jobs.
/// <param name="Hosts">Hosts the user may connect from (MySQL account host part): "localhost" when the
/// website runs on the database server, the web server's IPs when it does not. Ignored by SQL Server.</param>
public sealed record DbCreate(string Database, string User, string Password, string[]? Hosts = null);
public sealed record DbDelete(string Database, string User);
public sealed record DbPassword(string User, string Password, string Database, string[]? Hosts = null);

public sealed record DnsRecord(string Name, string Type, string Content, int Ttl = 3600, int? Priority = null);
/// <summary>Replaces all records of the zone except SOA/NS, which the DNS provider manages.</summary>
public sealed record DnsZoneApply(string Zone, DnsRecord[] Records);
public sealed record DnsZoneDelete(string Zone);

public sealed record FtpAccountApply(string Username, string Password, string SystemUser, string HomeSubPath);
public sealed record FtpAccountDelete(string Username);

public static class PayloadJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Serialize<T>(T payload) => JsonSerializer.Serialize(payload, Options);
    public static T Deserialize<T>(JsonElement e) => e.Deserialize<T>(Options) ?? throw new ArgumentException("Empty payload");
}

/// <param name="Values">"&lt;group&gt;.&lt;key&gt;" → value, e.g. "nginx.client_max_body_size" → "64M". Empty value = default.</param>
/// <param name="Providers">New providers.json content; the agent restarts itself to load it.</param>
public sealed record ServerConfigSet(Dictionary<string, string>? Values = null, string? Providers = null);

/// <param name="Version">Version of the agent binaries the panel serves under /downloads.</param>
/// <param name="Files">File name (e.g. "openhost-agent-linux-x64") → SHA-256 in hex. The agent picks its own.</param>
public sealed record AgentUpdate(string Version, Dictionary<string, string> Files);
