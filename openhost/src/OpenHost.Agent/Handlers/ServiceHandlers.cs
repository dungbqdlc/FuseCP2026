using System.Text.Json;
using OpenHost.Contracts;
using OpenHost.Contracts.Payloads;
using OpenHost.Providers;

namespace OpenHost.Agent.Handlers;

// Platform-neutral handlers: they translate job payloads into calls on the service interfaces.
// The same handlers drive Nginx on Linux and IIS on Windows.

public sealed class WebSiteApplyHandler(IOsManager os, IWebServer web, ICertificateManager? certs = null) : IJobHandler
{
    public string JobType => JobTypes.WebSiteApply;

    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<WebSiteApply>(payload);
        var spec = await BuildSpecAsync(os, web, certs, p.SiteId, p.SystemUser, p.Domains, p.PhpVersion, p.Enabled, p.Tls, p.ForceHttps, ct, p.Waf);
        await web.ApplySiteAsync(spec, ct);
        return JobOutcome.Ok(new { documentRoot = spec.DocumentRoot, tls = spec.TlsCertificatePath is not null });
    }

    internal static async Task<WebSiteSpec> BuildSpecAsync(IOsManager os, IWebServer web, ICertificateManager? certs,
        string siteId, string systemUser, string[] domains, string? php, bool enabled, bool tls, bool forceHttps, CancellationToken ct, string? waf = null)
    {
        Names.Require(domains.Length > 0, "domains");
        waf ??= WafModes.Off;
        Names.Require(WafModes.IsValid(waf), "WAF mode");
        await os.EnsureSystemUserAsync(systemUser, ct);
        var root = web.DocumentRootFor(systemUser, domains[0]);
        var isNew = !Directory.Exists(root);
        await os.EnsureDirectoryAsync(root, systemUser, ct);
        if (isNew) await os.WriteOwnedFileAsync(Path.Combine(root, "index.html"), WelcomePage(domains[0]), systemUser, ct);
        var cert = tls ? certs?.Find(siteId, domains[0]) : null;
        return new WebSiteSpec(siteId, systemUser, domains, php, enabled, root, cert?.CertificatePath, cert?.KeyPath, cert is not null && forceHttps, waf);
    }

    private static string WelcomePage(string domain) =>
        $"<!doctype html><meta charset=utf-8><title>{domain}</title><h1>{domain}</h1><p>Website is ready. Upload your files via FTP.</p>";
}

public sealed class WebSiteDeleteHandler(IOsManager os, IWebServer web, ICertificateManager? certs = null) : IJobHandler
{
    public string JobType => JobTypes.WebSiteDelete;

    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<WebSiteDelete>(payload);
        await web.DeleteSiteAsync(p.SiteId, p.SystemUser, ct);
        (certs as ICertificateCleanup)?.Forget(p.SiteId);
        if (p.RemoveFiles)
        {
            var siteDir = Path.GetDirectoryName(web.DocumentRootFor(p.SystemUser, p.PrimaryDomain))!;
            var home = os.HomeOf(p.SystemUser);
            var inside = siteDir.StartsWith(home + "/", StringComparison.Ordinal) || siteDir.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase);
            if (inside && !siteDir.Contains("..") && Directory.Exists(siteDir))
                Directory.Delete(siteDir, recursive: true);
        }
        return JobOutcome.Ok();
    }
}

public sealed class SslIssueHandler(IOsManager os, IWebServer web, ICertificateManager certs) : IJobHandler
{
    public string JobType => JobTypes.WebSslIssue;

    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<WebSslIssue>(payload);
        // Make sure the site answers HTTP on all names first: the ACME challenge is served from its root.
        var plain = await WebSiteApplyHandler.BuildSpecAsync(os, web, null, p.SiteId, p.SystemUser, p.Domains, p.PhpVersion, true, false, false, ct, p.Waf);
        await web.ApplySiteAsync(plain, ct);
        var cert = await certs.IssueAsync(p.SiteId, p.Domains, plain.DocumentRoot, ct);
        await web.ApplySiteAsync(plain with { TlsCertificatePath = cert.CertificatePath, TlsKeyPath = cert.KeyPath, ForceHttps = p.ForceHttps }, ct);
        return JobOutcome.Ok(new { certificate = cert.CertificatePath });
    }
}

/// <summary>Database jobs are the same for every engine; one handler instance per engine and job type.</summary>
public sealed class DbCreateHandler(IDatabaseServer db, string jobType) : IJobHandler
{
    public string JobType => jobType;
    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<DbCreate>(payload);
        await db.CreateDatabaseAsync(p.Database, ct);
        await db.CreateOrUpdateUserAsync(p.User, p.Password, [p.Database], p.Hosts ?? [], ct);
        return JobOutcome.Ok(new { engine = db.Engine });
    }
}

public sealed class DbDeleteHandler(IDatabaseServer db, string jobType) : IJobHandler
{
    public string JobType => jobType;
    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<DbDelete>(payload);
        await db.DeleteUserAsync(p.User, ct);
        await db.DeleteDatabaseAsync(p.Database, ct);
        return JobOutcome.Ok();
    }
}

public sealed class DbPasswordHandler(IDatabaseServer db, string jobType) : IJobHandler
{
    public string JobType => jobType;
    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<DbPassword>(payload);
        await db.CreateOrUpdateUserAsync(p.User, p.Password, [p.Database], p.Hosts ?? [], ct);
        return JobOutcome.Ok();
    }
}

public sealed class DnsApplyHandler(IDnsServer dns) : IJobHandler
{
    public string JobType => JobTypes.DnsZoneApply;
    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<DnsZoneApply>(payload);
        await dns.ApplyZoneAsync(p.Zone, p.Records.Select(r => new DnsRecordSpec(r.Name, r.Type, r.Content, r.Ttl, r.Priority)).ToList(), ct);
        return JobOutcome.Ok(new { records = p.Records.Length });
    }
}

public sealed class DnsDeleteHandler(IDnsServer dns) : IJobHandler
{
    public string JobType => JobTypes.DnsZoneDelete;
    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        await dns.DeleteZoneAsync(PayloadJson.Deserialize<DnsZoneDelete>(payload).Zone, ct);
        return JobOutcome.Ok();
    }
}

public sealed class FtpApplyHandler(IOsManager os, IFtpServer ftp) : IJobHandler
{
    public string JobType => JobTypes.FtpAccountApply;
    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<FtpAccountApply>(payload);
        Names.Require(p.HomeSubPath == "" || Names.IsSafeSubPath(p.HomeSubPath), "FTP folder");
        var home = os.HomeOf(p.SystemUser);
        var path = p.HomeSubPath == "" ? home : Path.Combine(home, p.HomeSubPath);
        await ftp.ApplyAccountAsync(p.Username, p.Password, path, p.SystemUser, ct);
        return JobOutcome.Ok(new { home = path });
    }
}

public sealed class FtpDeleteHandler(IFtpServer ftp) : IJobHandler
{
    public string JobType => JobTypes.FtpAccountDelete;
    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        await ftp.DeleteAccountAsync(PayloadJson.Deserialize<FtpAccountDelete>(payload).Username, ct);
        return JobOutcome.Ok();
    }
}
