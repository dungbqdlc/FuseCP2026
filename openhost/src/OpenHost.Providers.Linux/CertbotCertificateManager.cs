using OpenHost.Contracts;

namespace OpenHost.Providers.Linux;

/// <summary>Let's Encrypt through certbot's webroot mode; renewal is certbot's own timer.</summary>
public sealed class CertbotCertificateManager(CertbotSettings settings, ICommandRunner run) : ICertificateManager
{
    private static string CertName(string siteId) => $"openhost-{siteId}";

    public IssuedCertificate? Find(string siteId, string primaryDomain)
    {
        var dir = PosixPath.Combine(settings.LiveDir, CertName(siteId));
        var cert = PosixPath.Combine(dir, "fullchain.pem");
        var key = PosixPath.Combine(dir, "privkey.pem");
        return File.Exists(cert) && File.Exists(key) ? new IssuedCertificate(cert, key, null) : null;
    }

    public async Task<IssuedCertificate> IssueAsync(string siteId, IReadOnlyList<string> domains, string webRoot, CancellationToken ct)
    {
        Names.Require(Names.IsSiteId(siteId), "site id");
        Names.Require(domains.Count > 0 && domains.All(Names.IsDomain), "domain");
        var args = new List<string>
        {
            "certonly", "--webroot", "-w", webRoot, "--cert-name", CertName(siteId),
            "--non-interactive", "--agree-tos", "--keep-until-expiring", "--expand",
        };
        if (string.IsNullOrEmpty(settings.Email)) args.Add("--register-unsafely-without-email");
        else { args.Add("-m"); args.Add(settings.Email); }
        if (settings.Staging) args.Add("--staging");
        foreach (var d in domains) { args.Add("-d"); args.Add(d); }

        await run.RunCheckedAsync(settings.Certbot, args, ct: ct);
        return Find(siteId, domains[0]) ?? throw new InvalidOperationException("certbot reported success but the certificate files are missing.");
    }
}
