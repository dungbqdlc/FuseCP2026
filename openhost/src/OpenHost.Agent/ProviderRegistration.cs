using System.Text.Json;
using OpenHost.Agent.Handlers;
using OpenHost.Contracts;
using OpenHost.Providers;
using OpenHost.Providers.Linux;

namespace OpenHost.Agent;

/// <summary>Wires the providers enabled in providers.json into job handlers.</summary>
public static class ProviderRegistration
{
    public const string FileName = "providers.json";

    public static LinuxSettings LoadLinuxSettings(string dataDir)
    {
        var path = Path.Combine(dataDir, FileName);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<LinuxSettings>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) ?? new()
            : new LinuxSettings();
    }

    /// <summary>Extra capability strings (beyond job types) that tell the panel what a server offers, e.g. "php:8.3".</summary>
    public static IEnumerable<string> ExtraCapabilities(LinuxSettings s) =>
        s.Nginx.Enabled ? s.Nginx.PhpVersions.Select(v => $"php:{v}") : [];

    private static void AddDatabaseHandlers(IServiceCollection services, string create, string delete, string password, Func<IServiceProvider, IDatabaseServer>? engine = null)
    {
        engine ??= sp => sp.GetRequiredService<IDatabaseServer>();
        services.AddSingleton<IJobHandler>(sp => new DbCreateHandler(engine(sp), create));
        services.AddSingleton<IJobHandler>(sp => new DbDeleteHandler(engine(sp), delete));
        services.AddSingleton<IJobHandler>(sp => new DbPasswordHandler(engine(sp), password));
    }

    public static void AddProviders(IServiceCollection services, string dataDir)
    {
        services.AddSingleton<ICommandRunner, ProcessCommandRunner>();
        if (!OperatingSystem.IsLinux()) return; // Windows providers arrive in phase 2.

        var s = LoadLinuxSettings(dataDir);
        services.AddSingleton(s);
        services.AddSingleton<IOsManager>(sp => new LinuxOsManager(s.Os, sp.GetRequiredService<ICommandRunner>()));

        if (s.Nginx.Enabled)
        {
            services.AddSingleton<IWebServer>(sp => new NginxWebServer(s.Nginx, s.Os, sp.GetRequiredService<ICommandRunner>()));
            services.AddSingleton<IJobHandler>(sp => new WebSiteApplyHandler(sp.GetRequiredService<IOsManager>(), sp.GetRequiredService<IWebServer>(), sp.GetService<ICertificateManager>()));
            services.AddSingleton<IJobHandler, WebSiteDeleteHandler>();
        }
        if (s.Nginx.Enabled && s.Certbot.Enabled)
        {
            services.AddSingleton<ICertificateManager>(sp => new CertbotCertificateManager(s.Certbot, sp.GetRequiredService<ICommandRunner>()));
            services.AddSingleton<IJobHandler, SslIssueHandler>();
        }
        if (s.MariaDb.Enabled)
        {
            services.AddSingleton<IDatabaseServer>(sp => new MariaDbServer(s.MariaDb, sp.GetRequiredService<ICommandRunner>()));
            AddDatabaseHandlers(services, JobTypes.DbMySqlCreate, JobTypes.DbMySqlDelete, JobTypes.DbMySqlPassword);
        }
        if (s.PowerDns.Enabled)
        {
            services.AddSingleton<IDnsServer>(_ => new PowerDnsServer(s.PowerDns));
            services.AddSingleton<IJobHandler, DnsApplyHandler>();
            services.AddSingleton<IJobHandler, DnsDeleteHandler>();
        }
        if (s.PureFtpd.Enabled)
        {
            services.AddSingleton<IFtpServer>(sp => new PureFtpdServer(s.PureFtpd, sp.GetRequiredService<IOsManager>(), sp.GetRequiredService<ICommandRunner>()));
            services.AddSingleton<IJobHandler, FtpApplyHandler>();
            services.AddSingleton<IJobHandler, FtpDeleteHandler>();
        }
    }
}
