using OpenHost.Providers.Windows;

namespace OpenHost.Agent;

/// <summary>Windows: renews Let's Encrypt certificates before they expire and rebinds them in IIS.</summary>
public sealed class CertificateRenewalService(WindowsCertificateManager certs, IisWebServer iis, AcmeSettings settings, ILogger<CertificateRenewalService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); // let the agent connect first
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var n = await certs.RenewDueAsync(
                    (s, ct) => iis.BindCertificateAsync(s.SiteId, s.Domains, s.Thumbprint, ct),
                    (site, ex) => log.LogWarning(ex, "Certificate renewal failed for site {SiteId}", site), stoppingToken);
                if (n > 0) log.LogInformation("Renewed {Count} certificate(s)", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Certificate renewal run failed"); }
            await Task.Delay(TimeSpan.FromHours(Math.Max(1, settings.RenewCheckHours)), stoppingToken);
        }
    }
}
