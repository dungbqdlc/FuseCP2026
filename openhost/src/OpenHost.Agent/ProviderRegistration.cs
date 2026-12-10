using System.Text.Json;
using OpenHost.Agent.Handlers;
using OpenHost.Contracts;
using OpenHost.Providers;
using OpenHost.Providers.Linux;
using OpenHost.Providers.Windows;

namespace OpenHost.Agent;

/// <summary>
/// Wires the providers enabled in providers.json into job handlers. The file's shape depends on the OS:
/// Linux has nginx/certbot/mariaDb/pureFtpd, Windows has iis/msSql/iisFtp; both may enable powerDns,
/// which is reached over HTTP and works from either.
/// </summary>
public static class ProviderRegistration
{
    public const string FileName = "providers.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    private static string Read(string dataDir)
    {
        var path = Path.Combine(dataDir, FileName);
        return File.Exists(path) ? File.ReadAllText(path) : "{}";
    }

    public static LinuxSettings LoadLinuxSettings(string dataDir) => JsonSerializer.Deserialize<LinuxSettings>(Read(dataDir), Options) ?? new();
    public static WindowsSettings LoadWindowsSettings(string dataDir) => JsonSerializer.Deserialize<WindowsSettings>(Read(dataDir), Options) ?? new();

    /// <summary>The powerDns section, whichever OS the file was written for.</summary>
    public static PowerDnsSettings LoadPowerDns(string dataDir)
    {
        using var doc = JsonDocument.Parse(Read(dataDir), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.TryGetProperty("powerDns", out var p) ? p.Deserialize<PowerDnsSettings>(Options) ?? new() : new();
    }

    /// <summary>Extra capability strings (beyond job types) that tell the panel what a server offers, e.g. "php:8.3".</summary>
    public static IEnumerable<string> ExtraCapabilities(string dataDir)
    {
        if (OperatingSystem.IsLinux())
        {
            var s = LoadLinuxSettings(dataDir);
            if (!s.Nginx.Enabled) return [];
            var caps = s.Nginx.PhpVersions.Select(v => $"php:{v}").ToList();
            if (s.Nginx.Waf.Enabled) caps.Add(Capabilities.Waf);
            caps.Add(Capabilities.HttpsRedirect);
            return caps;
        }
        if (OperatingSystem.IsWindows())
        {
            var s = LoadWindowsSettings(dataDir);
            if (!s.Iis.Enabled) return [];
            var caps = s.Iis.PhpVersions.Keys.Select(v => $"php:{v}").ToList();
            if (File.Exists(s.Iis.UrlRewriteModule)) caps.Add(Capabilities.HttpsRedirect);
            return caps;
        }
        return [];
    }

    private static void AddDatabaseHandlers(IServiceCollection services, IDatabaseServer engine, string create, string delete, string password)
    {
        services.AddSingleton<IJobHandler>(new DbCreateHandler(engine, create));
        services.AddSingleton<IJobHandler>(new DbDeleteHandler(engine, delete));
        services.AddSingleton<IJobHandler>(new DbPasswordHandler(engine, password));
    }

    /// <summary>Throws unless the text is a providers.json this OS can load.</summary>
    /// <param name="current">The providers.json in use now; when given, moving os.hostingRoot away from existing accounts is refused.</param>
    public static void Validate(string json, string? current = null)
    {
        using (var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("the root must be a JSON object.");
        var windows = OperatingSystem.IsWindows();
        string root, oldRoot;
        if (windows)
        {
            root = (JsonSerializer.Deserialize<WindowsSettings>(json, Options) ?? new()).Os.HostingRoot;
            oldRoot = (JsonSerializer.Deserialize<WindowsSettings>(current ?? "{}", Options) ?? new()).Os.HostingRoot;
        }
        else
        {
            root = (JsonSerializer.Deserialize<LinuxSettings>(json, Options) ?? new()).Os.HostingRoot;
            oldRoot = (JsonSerializer.Deserialize<LinuxSettings>(current ?? "{}", Options) ?? new()).Os.HostingRoot;
        }
        CheckHostingRoot(root, current is null ? null : oldRoot, windows);
    }

    /// <summary>
    /// Website folders are derived from os.hostingRoot every time a site is applied, so the root must be a
    /// plain absolute path, and it may only change while the old root holds no hosting accounts.
    /// </summary>
    public static void CheckHostingRoot(string root, string? oldRoot, bool windows)
    {
        var ok = windows
            ? System.Text.RegularExpressions.Regex.IsMatch(root, @"^[A-Za-z]:\\[^<>:""/|?*]+$")
            : System.Text.RegularExpressions.Regex.IsMatch(root, @"^/[A-Za-z0-9._/-]+$");
        if (!ok || root.Contains("..")) throw new InvalidOperationException(windows
            ? $"os.hostingRoot '{root}' must be a full folder path such as D:\\Hosting."
            : $"os.hostingRoot '{root}' must be an absolute path of letters, digits, . _ - / (no spaces).");
        if (oldRoot is null) return;
        var cmp = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(root.TrimEnd('/', '\\'), oldRoot.TrimEnd('/', '\\'), cmp)) return;
        if (Directory.Exists(oldRoot) && Directory.EnumerateDirectories(oldRoot).Any())
            throw new InvalidOperationException(
                $"{oldRoot} still holds hosting accounts. Move its folders to {root} first (and on Linux run usermod -d for each account), then save again.");
    }

    public static void AddProviders(IServiceCollection services, string dataDir)
    {
        var runner = new ProcessCommandRunner();
        services.AddSingleton<ICommandRunner>(runner);
        var configurators = new List<IServiceConfigurator>();
        if (OperatingSystem.IsLinux()) AddLinux(services, LoadLinuxSettings(dataDir), runner, configurators);
        else if (OperatingSystem.IsWindows()) AddWindows(services, LoadWindowsSettings(dataDir), runner, configurators);
        // Always offered, even with no service enabled: providers.json is how services get enabled.
        var config = new ServerConfig(configurators, dataDir);
        services.AddSingleton<IJobHandler>(new ConfigGetHandler(config));
        services.AddSingleton<IJobHandler>(new ConfigSetHandler(config, AgentRestarter.Schedule));

        var dns = LoadPowerDns(dataDir);
        if (dns.Enabled)
        {
            var server = new PowerDnsServer(dns);
            services.AddSingleton<IJobHandler>(new DnsApplyHandler(server));
            services.AddSingleton<IJobHandler>(new DnsDeleteHandler(server));
        }
    }

    internal static void AddLinux(IServiceCollection services, LinuxSettings s, ICommandRunner run, List<IServiceConfigurator>? configurators = null)
    {
        configurators ??= [];
        var os = new LinuxOsManager(s.Os, run);
        if (s.Nginx.Enabled)
        {
            var web = new NginxWebServer(s.Nginx, s.Os, run);
            var certs = s.Certbot.Enabled ? new CertbotCertificateManager(s.Certbot, run) : null;
            services.AddSingleton<IJobHandler>(new WebSiteApplyHandler(os, web, certs));
            services.AddSingleton<IJobHandler>(new WebSiteDeleteHandler(os, web));
            if (certs is not null) services.AddSingleton<IJobHandler>(new SslIssueHandler(os, web, certs));
            if (s.Nginx.Upgrade.Enabled)
            {
                var upgrader = new NginxUpgrader(s.Nginx, run);
                services.AddSingleton<IJobHandler>(new NginxCheckHandler(upgrader));
                services.AddSingleton<IJobHandler>(new NginxUpgradeHandler(upgrader));
            }
            configurators.Add(new NginxConfigurator(s.Nginx, run));
            foreach (var v in s.Nginx.PhpVersions)
            {
                string[] Cmd(string[] c) => c.Select(a => a.Replace("{v}", v)).ToArray();
                var test = Cmd(s.Nginx.PhpTestCommand);
                var reload = Cmd(s.Nginx.PhpReloadCommand);
                configurators.Add(new PhpIniConfigurator(v, s.Nginx.PhpIniPath.Replace("{v}", v),
                    ct => run.RunAsync(test[0], test.Skip(1).ToArray(), null, ct),
                    ct => run.RunCheckedAsync(reload[0], reload.Skip(1).ToArray(), null, ct),
                    $"Sửa {s.Nginx.PhpIniPath.Replace("{v}", v)}, kiểm tra (php-fpm -t) rồi reload PHP-FPM {v}."));
            }
        }
        if (s.MariaDb.Enabled)
        {
            AddDatabaseHandlers(services, new MariaDbServer(s.MariaDb, run), JobTypes.DbMySqlCreate, JobTypes.DbMySqlDelete, JobTypes.DbMySqlPassword);
            configurators.Add(new MariaDbConfigurator(s.MariaDb, run));
        }
        if (s.PureFtpd.Enabled)
        {
            var ftp = new PureFtpdServer(s.PureFtpd, os, run);
            services.AddSingleton<IJobHandler>(new FtpApplyHandler(os, ftp));
            services.AddSingleton<IJobHandler>(new FtpDeleteHandler(ftp));
            configurators.Add(new PureFtpdConfigurator(s.PureFtpd, run));
        }
    }

    internal static void AddWindows(IServiceCollection services, WindowsSettings s, ICommandRunner run, List<IServiceConfigurator>? configurators = null)
    {
        configurators ??= [];
        var os = new WindowsOsManager(s.Os, run);
        if (s.Iis.Enabled)
        {
            var web = new IisWebServer(s.Iis, os, run);
            WindowsCertificateManager? certs = null;
            if (s.LetsEncrypt.Enabled)
            {
                s.LetsEncrypt.Store = s.Iis.CertificateStore;
                certs = new WindowsCertificateManager(s.LetsEncrypt, new AcmeClient(s.LetsEncrypt), new LocalMachineCertStore(s.Iis.CertificateStore));
                services.AddSingleton<IJobHandler>(new SslIssueHandler(os, web, certs));
                // The agent renews Windows certificates itself (certbot's timer does it on Linux).
                services.AddHostedService(sp => new CertificateRenewalService(certs, web, s.LetsEncrypt, sp.GetRequiredService<ILogger<CertificateRenewalService>>()));
            }
            services.AddSingleton<IJobHandler>(new WebSiteApplyHandler(os, web, certs));
            services.AddSingleton<IJobHandler>(new WebSiteDeleteHandler(os, web, certs));
            configurators.Add(new IisConfigurator(s.Iis, run));
            foreach (var (v, exe) in s.Iis.PhpVersions)
            {
                var dir = Path.GetDirectoryName(exe)!;
                configurators.Add(new PhpIniConfigurator(v, Path.Combine(dir, "php.ini"), null,
                    ct => web.RecyclePoolsAsync(ct),
                    $"Sửa {Path.Combine(dir, "php.ini")} rồi tái chế các app pool của OpenHost để php-cgi đọc lại.",
                    Path.Combine(dir, "php.ini-production")));
            }
        }
        if (s.MsSql.Enabled)
        {
            AddDatabaseHandlers(services, new MsSqlServer(s.MsSql, run), JobTypes.DbMsSqlCreate, JobTypes.DbMsSqlDelete, JobTypes.DbMsSqlPassword);
            configurators.Add(new MsSqlConfigurator(s.MsSql, run));
        }
        if (s.IisFtp.Enabled)
        {
            var ftp = new IisFtpServer(s.IisFtp, s.Iis, os, s.Os, run);
            services.AddSingleton<IJobHandler>(new FtpApplyHandler(os, ftp));
            services.AddSingleton<IJobHandler>(new FtpDeleteHandler(ftp));
            configurators.Add(new IisFtpConfigurator(s.IisFtp, s.Iis, run));
        }
    }
}
