namespace OpenHost.Providers;

// Platform-neutral service contracts. Each has a Linux and a Windows implementation
// (Nginx vs IIS, MariaDB vs SQL Server, ...). Only operations every platform can honour belong here.
// Every method is idempotent: calling it twice leaves the server in the same state as calling it once.

public sealed record WebSiteSpec(
    string SiteId,
    string SystemUser,
    IReadOnlyList<string> Domains,
    string? PhpVersion,
    bool Enabled,
    string DocumentRoot,
    string? TlsCertificatePath = null,
    string? TlsKeyPath = null,
    bool ForceHttps = false,
    string Waf = "off");

public interface IOsManager
{
    /// <summary>Home directory of a hosting account; websites live under it.</summary>
    string HomeOf(string systemUser);
    Task EnsureSystemUserAsync(string systemUser, CancellationToken ct);
    Task DeleteSystemUserAsync(string systemUser, CancellationToken ct);
    Task EnsureDirectoryAsync(string path, string systemUser, CancellationToken ct);
    /// <summary>Writes a file inside the account's home, owned by the account.</summary>
    Task WriteOwnedFileAsync(string path, string content, string systemUser, CancellationToken ct);
    Task<long> GetDirectorySizeBytesAsync(string path, CancellationToken ct);
}

public interface IWebServer
{
    string Kind { get; }
    /// <summary>Default document root for a site, e.g. /var/www/openhost/USER/DOMAIN/public_html.</summary>
    string DocumentRootFor(string systemUser, string primaryDomain);
    Task ApplySiteAsync(WebSiteSpec site, CancellationToken ct);
    Task DeleteSiteAsync(string siteId, string systemUser, CancellationToken ct);
}

public sealed record IssuedCertificate(string CertificatePath, string KeyPath, DateTimeOffset? NotAfter);

public interface ICertificateManager
{
    Task<IssuedCertificate> IssueAsync(string siteId, IReadOnlyList<string> domains, string webRoot, CancellationToken ct);
    /// <summary>A certificate issued earlier for this site, if one exists.</summary>
    IssuedCertificate? Find(string siteId, string primaryDomain);
}

/// <summary>Certificate managers that keep per-site state (Windows) drop it when the site is deleted.</summary>
public interface ICertificateCleanup
{
    void Forget(string siteId);
}

public interface IDatabaseServer
{
    string Engine { get; }
    Task CreateDatabaseAsync(string name, CancellationToken ct);
    Task DeleteDatabaseAsync(string name, CancellationToken ct);
    /// <summary>Creates or updates the login and grants it the databases.</summary>
    /// <param name="hosts">Hosts the login may connect from (MySQL); empty means the engine default. Accounts
    /// for other hosts are removed, so moving a website to another server moves its database access too.</param>
    Task CreateOrUpdateUserAsync(string user, string password, IReadOnlyList<string> databases, IReadOnlyList<string> hosts, CancellationToken ct);
    /// <summary>Removes the login everywhere it exists.</summary>
    Task DeleteUserAsync(string user, CancellationToken ct);
    Task<long> GetDatabaseSizeBytesAsync(string name, CancellationToken ct);
}

public sealed record DnsRecordSpec(string Name, string Type, string Content, int Ttl, int? Priority = null);

public interface IDnsServer
{
    /// <summary>Creates the zone if missing and replaces its records (SOA and NS stay under provider control).</summary>
    Task ApplyZoneAsync(string zone, IReadOnlyList<DnsRecordSpec> records, CancellationToken ct);
    Task DeleteZoneAsync(string zone, CancellationToken ct);
    Task<IReadOnlyList<DnsRecordSpec>> GetRecordsAsync(string zone, CancellationToken ct);
}

public interface IFtpServer
{
    Task ApplyAccountAsync(string username, string password, string homePath, string systemUser, CancellationToken ct);
    Task DeleteAccountAsync(string username, CancellationToken ct);
}
