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

    internal static string Bindings(IEnumerable<string> domains) => string.Join(',', domains.Select(d => $"http/*:80:{d}"));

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

        // Site and bindings.
        var bindings = Bindings(site.Domains);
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

    public async Task DeleteSiteAsync(string siteId, string systemUser, CancellationToken ct)
    {
        Names.Require(Names.IsSiteId(siteId), "site id");
        var name = NameOf(siteId);
        if ((await AppCmdTry(ct, "list", "site", name)).Ok) await AppCmd(ct, "delete", "site", name);
        if ((await AppCmdTry(ct, "list", "apppool", name)).Ok) await AppCmd(ct, "delete", "apppool", name);
        await os.RevokeAsync(os.HomeOf(systemUser), PoolIdentity(siteId), ct);
    }
}
