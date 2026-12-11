using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Certes;
using Certes.Acme;
using Certes.Acme.Resource;

namespace OpenHost.Providers.Windows;

/// <summary>Let's Encrypt (or any ACME server) settings for Windows servers.</summary>
public sealed class AcmeSettings
{
    public bool Enabled { get; set; }
    /// <summary>Contact for expiry notices from the CA. Optional.</summary>
    public string? Email { get; set; }
    /// <summary>Use Let's Encrypt staging (untrusted test certificates, higher rate limits).</summary>
    public bool Staging { get; set; }
    /// <summary>Overrides the ACME directory (e.g. another CA). Empty: Let's Encrypt production or staging.</summary>
    public string? DirectoryUrl { get; set; }
    /// <summary>Account key and per-site certificate state.</summary>
    public string DataDir { get; set; } = @"C:\ProgramData\OpenHost\Agent\acme";
    /// <summary>Certificate store (LocalMachine) the certificates go to. WebHosting is meant for many SNI certificates.</summary>
    public string Store { get; set; } = "WebHosting";
    /// <summary>Renew when a certificate expires within this many days.</summary>
    public int RenewDaysBefore { get; set; } = 30;
    /// <summary>How often the agent looks for certificates to renew.</summary>
    public int RenewCheckHours { get; set; } = 12;

    public Uri Directory => !string.IsNullOrWhiteSpace(DirectoryUrl) ? new Uri(DirectoryUrl)
        : Staging ? WellKnownServers.LetsEncryptStagingV2 : WellKnownServers.LetsEncryptV2;
}

/// <summary>The issued certificate (with private key) and its intermediates.</summary>
public sealed record AcmeCertificate(X509Certificate2 Certificate, X509Certificate2[] Issuers);

/// <summary>
/// Minimal ACME client (RFC 8555, HTTP-01) built on Certes. The caller publishes each challenge
/// token, typically as a file under the site's /.well-known/acme-challenge/. Cross-platform, so it is
/// tested against Pebble on Linux too.
/// </summary>
public sealed class AcmeClient(AcmeSettings settings, HttpClient? http = null)
{
    public delegate Task Publish(string token, string keyAuthorization, CancellationToken ct);
    public delegate Task Unpublish(string token, CancellationToken ct);

    private string AccountKeyPath
    {
        get
        {
            // One account per ACME directory: staging and production keys must not be mixed.
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.Directory.AbsoluteUri)))[..12].ToLowerInvariant();
            return Path.Combine(settings.DataDir, $"account-{id}.pem");
        }
    }

    private async Task<IAcmeContext> ContextAsync(CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(settings.DataDir);
        var client = http is null ? null : new AcmeHttpClient(settings.Directory, http);
        if (File.Exists(AccountKeyPath))
        {
            var key = KeyFactory.FromPem(await File.ReadAllTextAsync(AccountKeyPath, ct));
            var existing = new AcmeContext(settings.Directory, key, client);
            await existing.Account(); // looks the account up by key
            return existing;
        }
        var acme = new AcmeContext(settings.Directory, null, client);
        var contacts = string.IsNullOrWhiteSpace(settings.Email) ? new List<string>() : [$"mailto:{settings.Email}"];
        await acme.NewAccount(contacts, true);
        await File.WriteAllTextAsync(AccountKeyPath, acme.AccountKey.ToPem(), ct);
        return acme;
    }

    /// <summary>Orders a certificate for <paramref name="domains"/> (first one is the subject) and returns it with its private key.</summary>
    public async Task<AcmeCertificate> IssueAsync(IReadOnlyList<string> domains, Publish publish, Unpublish unpublish, CancellationToken ct)
    {
        var acme = await ContextAsync(ct);
        var order = await acme.NewOrder(domains.ToList());
        var published = new List<string>();
        try
        {
            foreach (var authz in await order.Authorizations())
            {
                var res = await authz.Resource();
                if (res.Status == AuthorizationStatus.Valid) continue; // still valid from an earlier order
                var challenge = await authz.Http() ?? throw new InvalidOperationException($"The CA offers no HTTP-01 challenge for {res.Identifier.Value}.");
                await publish(challenge.Token, challenge.KeyAuthz, ct);
                published.Add(challenge.Token);
                await challenge.Validate();
                for (var i = 0; ; i++)
                {
                    await Task.Delay(i == 0 ? 500 : 2000, ct);
                    res = await authz.Resource();
                    if (res.Status == AuthorizationStatus.Valid) break;
                    if (res.Status is AuthorizationStatus.Invalid or AuthorizationStatus.Revoked or AuthorizationStatus.Expired || i > 30)
                    {
                        var ch = res.Challenges?.FirstOrDefault(c => c.Type == ChallengeTypes.Http01);
                        throw new InvalidOperationException($"Domain validation failed for {res.Identifier.Value}: {ch?.Error?.Detail ?? res.Status.ToString()}. " +
                            "Check that the domain points to this server and port 80 is reachable.");
                    }
                }
            }

            var key = KeyFactory.NewKey(KeyAlgorithm.RS256);
            var chain = await order.Generate(new CsrInfo { CommonName = domains[0] }, key);
            // Build the PFX with .NET: Certes' PfxBuilder insists on a chain to a root it knows.
            using var withKey = X509Certificate2.CreateFromPem(chain.Certificate.ToPem(), key.ToPem());
            // Re-import so the key is persistable on Windows (PEM keys are ephemeral there).
            var cert = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null,
                OperatingSystem.IsWindows() ? X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable : X509KeyStorageFlags.Exportable);
            var issuers = chain.Issuers.Select(i => X509CertificateLoader.LoadCertificate(i.ToDer())).ToArray();
            return new AcmeCertificate(cert, issuers);
        }
        finally
        {
            foreach (var t in published) { try { await unpublish(t, CancellationToken.None); } catch { } }
        }
    }
}
