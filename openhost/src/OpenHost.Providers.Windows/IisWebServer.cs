using OpenHost.Contracts;

namespace OpenHost.Providers.Windows;

/// <summary>
/// IIS through appcmd.exe. One site + one app pool per website, both named "openhost-{siteId}".
/// The pool runs as its own virtual account (IIS AppPool\openhost-...) with anonymous requests mapped to it,
/// and only that account (plus the package group) has rights on the site folder: the IIS counterpart
/// of the per-site PHP-FPM pool on Linux. Handler and PHP settings are stored in applicationHost.config
/// (/commit:apphost), so the customer's own web.config is never touched.
/// </summary>
public sealed class IisWebServer(IisSettings settings, WindowsOsManager os, ICommandRunner run) : IWebServer
{
    public const string PhpHandlerName = "OpenHost-PHP";
    public string Kind => "iis";

    public static string NameOf(string siteId) => $"openhost-{siteId}";
    public static string PoolIdentity(string siteId) => $@"IIS AppPool\{NameOf(siteId)}";

    public string DocumentRootFor(string systemUser, string primaryDomain)
    {
        Names.Require(Names.IsDomain(primaryDomain), "domain");
        return WinPath.Combine(os.HomeOf(systemUser), primaryDomain, "wwwroot");
    }

    private Task<CommandResult> AppCmd(CancellationToken ct, params string[] args) => run.RunCheckedAsync(settings.AppCmd, args, ct: ct);
    private Task<CommandResult> AppCmdTry(CancellationToken ct, params string[] args) => run.RunAsync(settings.AppCmd, args, ct: ct);

    /// <summary>Recycles every OpenHost app pool, so php-cgi processes restart and re-read php.ini.</summary>
    public async Task RecyclePoolsAsync(CancellationToken ct)
    {
        var r = await AppCmd(ct, "list", "apppool", "/text:name");
        foreach (var name in r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(n => n.StartsWith("openhost-", StringComparison.Ordinal)))
            await AppCmdTry(ct, "recycle", "apppool", $"/apppool.name:{name}"); // a stopped pool cannot recycle: fine
    }

    /// <summary>Fixed app id for OpenHost's http.sys SSL bindings (netsh needs one).</summary>
    public const string SslAppId = "{4dc3e181-e14b-4a21-b022-59fc669b0914}";
    public const string HttpsRuleName = "OpenHost-HTTPS";

    internal static string Bindings(IEnumerable<string> domains, bool https = false) =>
        string.Join(',', domains.Select(d => $"http/*:80:{d}").Concat(https ? domains.Select(d => $"https/*:443:{d}") : []));

    /// <summary>URL Rewrite is an add-on; forcing HTTPS needs it.</summary>
    public bool CanRedirectToHttps => settings.UrlRewriteModule is { Length: > 0 } m && File.Exists(m);

    public async Task ApplySiteAsync(WebSiteSpec site, CancellationToken ct)
    {
        Names.Require(Names.IsSiteId(site.SiteId), "site id");
        Names.Require(site.Domains.Count > 0 && site.Domains.All(Names.IsDomain), "domain");
        if (!WinPath.IsInside(site.DocumentRoot, os.HomeOf(site.SystemUser))) throw new ArgumentException("Document root must be inside the account's home.");
        if (site.Waf != WafModes.Off) throw new NotSupportedException("The WAF is only available on Linux (nginx + ModSecurity) for now.");
        string? php = null;
        if (site.PhpVersion is not null && !settings.PhpVersions.TryGetValue(site.PhpVersion, out php))
            throw new ArgumentException($"PHP {site.PhpVersion} is not installed on this server.");

        var name = NameOf(site.SiteId);

        // App pool: its own identity, no managed code unless classic ASP.NET was configured.
        if (!(await AppCmdTry(ct, "list", "apppool", name)).Ok)
            await AppCmd(ct, "add", "apppool", $"/name:{name}");
        await AppCmd(ct, "set", "apppool", name, "/processModel.identityType:ApplicationPoolIdentity",
            "/processModel.loadUserProfile:true", "/managedPipelineMode:Integrated", $"/managedRuntimeVersion:{settings.ManagedRuntimeVersion}");

        // Files: the pool may change its own site folder and only list the package home.
        var siteDir = WinPath.Directory(site.DocumentRoot)!;
        await os.GrantTraverseAsync(os.HomeOf(site.SystemUser), PoolIdentity(site.SiteId), ct);
        await os.GrantModifyAsync(siteDir, PoolIdentity(site.SiteId), ct);

        // Site and bindings: https/*:443:<name> per domain (SNI) once a certificate is there.
        var thumbprint = WindowsCertificateManager.ThumbprintOf(site.TlsCertificatePath);
        var oldHttps = await HttpsHostsAsync(name, ct);
        var bindings = Bindings(site.Domains, thumbprint is not null);
        if (!(await AppCmdTry(ct, "list", "site", name)).Ok)
            await AppCmd(ct, "add", "site", $"/name:{name}", $"/physicalPath:{site.DocumentRoot}", $"/bindings:{bindings}");
        else
        {
            await AppCmd(ct, "set", "site", $"/site.name:{name}", $"/bindings:{bindings}");
            await AppCmd(ct, "set", "vdir", $"{name}/", $"/physicalPath:{site.DocumentRoot}");
        }
        await AppCmd(ct, "set", "app", $"{name}/", $"/applicationPool:{name}");
        // Anonymous requests run as the pool identity (empty userName), not the shared IUSR account.
        await AppCmd(ct, "set", "config", name, "/section:system.webServer/security/authentication/anonymousAuthentication",
            "/enabled:true", "/userName:", "/commit:apphost");

        // ACME HTTP-01 tokens have no file extension; let IIS serve them as text from the site's own folder.
        var acmePath = $"{name}/.well-known/acme-challenge";
        await AppCmdTry(ct, "set", "config", acmePath, "/section:system.webServer/staticContent", "/-[fileExtension='.']", "/commit:apphost");
        await AppCmd(ct, "set", "config", acmePath, "/section:system.webServer/staticContent", "/+[fileExtension='.',mimeType='text/plain']", "/commit:apphost");

        // TLS: SNI flag on each https binding, certificate bound in http.sys per host name.
        if (thumbprint is not null) await BindCertificateAsync(site.SiteId, site.Domains, thumbprint, ct);
        foreach (var gone in oldHttps.Except(thumbprint is null ? [] : site.Domains, StringComparer.OrdinalIgnoreCase))
            await DeleteSslCertAsync(gone, ct);
        await ApplyHttpsRedirectAsync(name, thumbprint is not null && site.ForceHttps, ct);

        // PHP through FastCGI: register php-cgi.exe once per server, then map *.php for this site.
        await AppCmdTry(ct, "set", "config", name, "/section:system.webServer/handlers", $"/-[name='{PhpHandlerName}']", "/commit:apphost");
        if (php is not null)
        {
            var fastCgi = await AppCmdTry(ct, "list", "config", "/section:system.webServer/fastCgi");
            if (!fastCgi.StdOut.Contains($"fullPath=\"{php}\"", StringComparison.OrdinalIgnoreCase))
                await AppCmd(ct, "set", "config", "/section:system.webServer/fastCgi", $"/+[fullPath='{php}']", "/commit:apphost");
            await AppCmd(ct, "set", "config", name, "/section:system.webServer/handlers",
                $"/+[@start,name='{PhpHandlerName}',path='*.php',verb='GET,HEAD,POST',modules='FastCgiModule',scriptProcessor='{php}',resourceType='Either']",
                "/commit:apphost");
            await AppCmdTry(ct, "set", "config", name, "/section:system.webServer/defaultDocument", "/+files.[@start,value='index.php']", "/commit:apphost");
        }

        // Suspended sites are stopped and stay stopped across reboots.
        await AppCmd(ct, "set", "site", $"/site.name:{name}", $"/serverAutoStart:{(site.Enabled ? "true" : "false")}");
        await AppCmdTry(ct, site.Enabled ? "start" : "stop", "site", $"/site.name:{name}");
        await AppCmdTry(ct, site.Enabled ? "start" : "stop", "apppool", $"/apppool.name:{name}");
    }

    /// <summary>Points the site's https bindings at a certificate in the WebHosting store (also used after renewal).</summary>
    public async Task BindCertificateAsync(string siteId, IReadOnlyList<string> domains, string thumbprint, CancellationToken ct)
    {
        Names.Require(Names.IsSiteId(siteId), "site id");
        Names.Require(System.Text.RegularExpressions.Regex.IsMatch(thumbprint, "^[0-9A-Fa-f]{40}$"), "thumbprint");
        var name = NameOf(siteId);
        foreach (var d in domains)
        {
            Names.Require(Names.IsDomain(d), "domain");
            await AppCmd(ct, "set", "site", $"/site.name:{name}", $"/bindings.[protocol='https',bindingInformation='*:443:{d}'].sslFlags:1");
            await DeleteSslCertAsync(d, ct);
            await run.RunCheckedAsync(settings.Netsh, ["http", "add", "sslcert", $"hostnameport={d}:443", $"certhash={thumbprint}",
                $"appid={SslAppId}", $"certstorename={settings.CertificateStore}"], ct: ct);
        }
    }

    private Task<CommandResult> DeleteSslCertAsync(string domain, CancellationToken ct) =>
        run.RunAsync(settings.Netsh, ["http", "delete", "sslcert", $"hostnameport={domain}:443"], ct: ct);

    /// <summary>Host names of the site's current https bindings (empty if the site does not exist).</summary>
    private async Task<string[]> HttpsHostsAsync(string name, CancellationToken ct)
    {
        var r = await AppCmdTry(ct, "list", "site", name, "/text:bindings");
        if (!r.Ok) return [];
        return r.StdOut.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(b => b.StartsWith("https/", StringComparison.OrdinalIgnoreCase))
            .Select(b => b[(b.LastIndexOf(':') + 1)..]).Where(Names.IsDomain).ToArray();
    }

    private async Task ApplyHttpsRedirectAsync(string name, bool on, CancellationToken ct)
    {
        if (!CanRedirectToHttps) return; // without URL Rewrite the site simply answers on both
        var rule = $"[name='{HttpsRuleName}']";
        await AppCmdTry(ct, "set", "config", name, "/section:system.webServer/rewrite/rules", $"/-{rule}", "/commit:apphost");
        if (!on) return;
        await AppCmd(ct, "set", "config", name, "/section:system.webServer/rewrite/rules",
            $"/+[name='{HttpsRuleName}',stopProcessing='True']", "/commit:apphost");
        await AppCmd(ct, "set", "config", name, "/section:system.webServer/rewrite/rules",
            $"/{rule}.match.url:(.*)",
            $"/+{rule}.conditions.[input='{{HTTPS}}',pattern='^OFF$']",
            $"/+{rule}.conditions.[input='{{REQUEST_URI}}',pattern='^/\\.well-known/acme-challenge/',negate='True']",
            $"/{rule}.action.type:Redirect", $"/{rule}.action.url:https://{{HTTP_HOST}}/{{R:1}}", $"/{rule}.action.redirectType:Permanent",
            "/commit:apphost");
    }

    public async Task DeleteSiteAsync(string siteId, string systemUser, CancellationToken ct)
    {
        Names.Require(Names.IsSiteId(siteId), "site id");
        var name = NameOf(siteId);
        foreach (var d in await HttpsHostsAsync(name, ct)) await DeleteSslCertAsync(d, ct);
        if ((await AppCmdTry(ct, "list", "site", name)).Ok) await AppCmd(ct, "delete", "site", name);
        if ((await AppCmdTry(ct, "list", "apppool", name)).Ok) await AppCmd(ct, "delete", "apppool", name);
        await os.RevokeAsync(os.HomeOf(systemUser), PoolIdentity(siteId), ct);
    }
}
