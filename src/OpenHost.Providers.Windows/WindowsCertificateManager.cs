using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using OpenHost.Contracts;

namespace OpenHost.Providers.Windows;

/// <summary>LocalMachine certificate stores, behind an interface so the manager can be tested off Windows.</summary>
public interface ICertStore
{
    bool Contains(string thumbprint);
    void Add(X509Certificate2 certificate, IEnumerable<X509Certificate2> intermediates);
    void Remove(string thumbprint);
}

public sealed class LocalMachineCertStore(string storeName) : ICertStore
{
    private X509Store Open(string name, OpenFlags flags)
    {
        var s = new X509Store(name, StoreLocation.LocalMachine);
        s.Open(flags);
        return s;
    }

    public bool Contains(string thumbprint)
    {
        using var s = Open(storeName, OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        return s.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false).Count > 0;
    }

    public void Add(X509Certificate2 certificate, IEnumerable<X509Certificate2> intermediates)
    {
        using (var s = Open(storeName, OpenFlags.ReadWrite)) s.Add(certificate);
        // http.sys builds the chain it sends from the machine's Intermediate store.
        using var ca = Open("CA", OpenFlags.ReadWrite);
        foreach (var i in intermediates) ca.Add(i);
    }

    public void Remove(string thumbprint)
    {
        using var s = Open(storeName, OpenFlags.ReadWrite);
        foreach (var c in s.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false)) s.Remove(c);
    }
}

/// <summary>What the agent remembers about a site's certificate, for Find() and renewal.</summary>
public sealed record SiteCertificateState(string SiteId, string[] Domains, string WebRoot, string Thumbprint, DateTimeOffset NotAfter);

/// <summary>
/// Let's Encrypt on Windows: HTTP-01 through the site's own folder (served by IIS), certificate into the
/// LocalMachine\WebHosting store, IIS binds it per host name (SNI). The agent renews it itself
/// (<see cref="RenewDueAsync"/>), unlike Linux where certbot's timer does.
/// </summary>
public sealed class WindowsCertificateManager(AcmeSettings settings, AcmeClient acme, ICertStore store) : ICertificateManager, ICertificateCleanup
{
    public const string CertPrefix = "cert:";
    public static string? ThumbprintOf(string? certificatePath) =>
        certificatePath is not null && certificatePath.StartsWith(CertPrefix, StringComparison.Ordinal) ? certificatePath[CertPrefix.Length..] : null;

    private string StatePath(string siteId) => Path.Combine(settings.DataDir, "sites", $"{siteId}.json");

    public SiteCertificateState? LoadState(string siteId)
    {
        var p = StatePath(siteId);
        return File.Exists(p) ? JsonSerializer.Deserialize<SiteCertificateState>(File.ReadAllText(p)) : null;
    }

    public IEnumerable<SiteCertificateState> AllStates()
    {
        var dir = Path.Combine(settings.DataDir, "sites");
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.GetFiles(dir, "*.json"))
        {
            SiteCertificateState? s = null;
            try { s = JsonSerializer.Deserialize<SiteCertificateState>(File.ReadAllText(f)); } catch (JsonException) { }
            if (s is not null) yield return s;
        }
    }

    public IssuedCertificate? Find(string siteId, string primaryDomain)
    {
        var s = LoadState(siteId);
        return s is not null && store.Contains(s.Thumbprint) ? new IssuedCertificate(CertPrefix + s.Thumbprint, "", s.NotAfter) : null;
    }

    public async Task<IssuedCertificate> IssueAsync(string siteId, IReadOnlyList<string> domains, string webRoot, CancellationToken ct)
    {
        Names.Require(Names.IsSiteId(siteId), "site id");
        Names.Require(domains.Count > 0 && domains.All(Names.IsDomain), "domain");
        // Same names and still far from expiry: keep it (the job may be retried).
        var old = LoadState(siteId);
        if (old is not null && old.Domains.SequenceEqual(domains) && store.Contains(old.Thumbprint)
            && old.NotAfter - DateTimeOffset.UtcNow > TimeSpan.FromDays(settings.RenewDaysBefore))
            return new IssuedCertificate(CertPrefix + old.Thumbprint, "", old.NotAfter);

        var challengeDir = WinPath.Combine(webRoot, ".well-known", "acme-challenge");
        var issued = await acme.IssueAsync(domains,
            async (token, keyAuthz, c) =>
            {
                Directory.CreateDirectory(challengeDir);
                await File.WriteAllTextAsync(WinPath.Combine(challengeDir, token), keyAuthz, c);
                await WarmUpAsync(domains, token, keyAuthz, c);
            },
            (token, _) => { File.Delete(WinPath.Combine(challengeDir, token)); return Task.CompletedTask; }, ct);

        var cert = issued.Certificate;
        store.Add(cert, issued.Issuers);
        var state = new SiteCertificateState(siteId, [.. domains], webRoot, cert.Thumbprint, new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero));
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath(siteId))!);
        await File.WriteAllTextAsync(StatePath(siteId), JsonSerializer.Serialize(state), ct);
        // The old certificate stays in the store until IIS no longer points at it; the caller removes it.
        return new IssuedCertificate(CertPrefix + cert.Thumbprint, "", state.NotAfter);
    }

    /// <summary>
    /// Fetches the challenge locally before the CA does. A new site's app pool can take longer to start than the
    /// CA waits for an answer; this starts it and checks that IIS serves the token. Failures are left to the CA.
    /// </summary>
    private static async Task WarmUpAsync(IReadOnlyList<string> domains, string token, string keyAuthz, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        foreach (var domain in domains)
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1/.well-known/acme-challenge/{token}");
                    req.Headers.Host = domain;
                    using var res = await http.SendAsync(req, ct);
                    if (res.IsSuccessStatusCode && (await res.Content.ReadAsStringAsync(ct)).Trim() == keyAuthz) break;
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
    }

    /// <summary>Drops a certificate that no site uses any more.</summary>
    public void RemoveIfUnused(string thumbprint)
    {
        if (AllStates().Any(s => s.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase))) return;
        store.Remove(thumbprint);
    }

    public void Forget(string siteId)
    {
        var s = LoadState(siteId);
        if (s is null) return;
        File.Delete(StatePath(siteId));
        RemoveIfUnused(s.Thumbprint);
    }

    /// <summary>Renews certificates close to expiry and hands each new one to <paramref name="rebind"/>.</summary>
    public async Task<int> RenewDueAsync(Func<SiteCertificateState, CancellationToken, Task> rebind, Action<string, Exception> onError, CancellationToken ct)
    {
        var renewed = 0;
        foreach (var s in AllStates().ToList())
        {
            if (s.NotAfter - DateTimeOffset.UtcNow > TimeSpan.FromDays(settings.RenewDaysBefore)) continue;
            try
            {
                File.Delete(StatePath(s.SiteId)); // forces a new order
                var cert = await IssueAsync(s.SiteId, s.Domains, s.WebRoot, ct);
                await rebind(LoadState(s.SiteId)!, ct);
                if (!ThumbprintOf(cert.CertificatePath)!.Equals(s.Thumbprint, StringComparison.OrdinalIgnoreCase)) RemoveIfUnused(s.Thumbprint);
                renewed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep the old state so the next run tries again; the old certificate keeps serving meanwhile.
                if (LoadState(s.SiteId) is null)
                    await File.WriteAllTextAsync(StatePath(s.SiteId), JsonSerializer.Serialize(s), CancellationToken.None);
                onError(s.SiteId, ex);
            }
        }
        return renewed;
    }
}
