namespace OpenHost.Providers;

// Platform-neutral service contracts. Each has a Linux and a Windows implementation
// (see the design doc): Nginx/Apache vs IIS, MariaDB/PostgreSQL vs SQL Server, and so on.
// Only operations every platform can honour belong here; platform extras go in provider settings.

public enum SiteState { Running, Stopped }

public sealed record WebSiteSpec(
    string SiteId,
    string SystemUser,          // Linux user or Windows app pool identity that owns the files
    string RootPath,
    IReadOnlyList<string> Domains,
    string Runtime,             // e.g. "php-8.3", "static", "aspnetcore"
    bool HttpsRedirect);

public interface IWebServer
{
    Task CreateOrUpdateSiteAsync(WebSiteSpec site, CancellationToken ct);
    Task DeleteSiteAsync(string siteId, CancellationToken ct);
    Task SetSiteStateAsync(string siteId, SiteState state, CancellationToken ct);
    Task InstallCertificateAsync(string siteId, string certificatePem, string privateKeyPem, CancellationToken ct);
    Task<IReadOnlyList<string>> ListSitesAsync(CancellationToken ct);
}

public sealed record DatabaseSpec(string Name, string Owner, long? QuotaMb);

public interface IDatabaseServer
{
    string Engine { get; } // "mariadb", "mysql", "postgresql", "mssql"
    Task CreateDatabaseAsync(DatabaseSpec database, CancellationToken ct);
    Task DeleteDatabaseAsync(string name, CancellationToken ct);
    Task CreateOrUpdateUserAsync(string user, string password, IReadOnlyList<string> databases, CancellationToken ct);
    Task DeleteUserAsync(string user, CancellationToken ct);
    Task<long> GetDatabaseSizeBytesAsync(string name, CancellationToken ct);
}

public sealed record DnsRecordSpec(string Name, string Type, string Content, int Ttl, int? Priority = null);

public interface IDnsServer
{
    Task CreateOrReplaceZoneAsync(string zone, IReadOnlyList<DnsRecordSpec> records, CancellationToken ct);
    Task DeleteZoneAsync(string zone, CancellationToken ct);
    Task<IReadOnlyList<DnsRecordSpec>> GetRecordsAsync(string zone, CancellationToken ct);
}

public interface IFtpServer
{
    Task CreateOrUpdateAccountAsync(string username, string password, string homePath, string systemUser, CancellationToken ct);
    Task DeleteAccountAsync(string username, CancellationToken ct);
}

public interface IOsManager
{
    Task EnsureSystemUserAsync(string username, string homePath, CancellationToken ct);
    Task DeleteSystemUserAsync(string username, CancellationToken ct);
    Task SetDiskQuotaAsync(string username, long quotaMb, CancellationToken ct);
    Task<long> GetDirectorySizeBytesAsync(string path, CancellationToken ct);
}
