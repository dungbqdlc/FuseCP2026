using OpenHost.Contracts;
using OpenHost.Providers;
using OpenHost.Providers.Linux;

namespace OpenHost.Tests;

/// <summary>Fake command runner: records calls, fails the ones a predicate selects.</summary>
public sealed class FakeRunner(Func<string, IReadOnlyList<string>, bool>? fail = null, Func<string, IReadOnlyList<string>, string?, string>? output = null) : ICommandRunner
{
    public List<(string File, string[] Args, string? Stdin)> Calls { get; } = new();
    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, string? stdin = null, CancellationToken ct = default)
    {
        Calls.Add((file, args.ToArray(), stdin));
        var failed = fail?.Invoke(file, args) ?? false;
        return Task.FromResult(new CommandResult(failed ? 1 : 0, output?.Invoke(file, args, stdin) ?? "", failed ? "simulated failure" : ""));
    }
}

public class LinuxProviderTests : IDisposable
{
    // The Linux provider works with POSIX paths only. On a Windows runner, a rooted "/..." path resolves
    // against the current drive, so build the temp root that way to keep the tests portable.
    private readonly string _root = PosixPath.Combine(OperatingSystem.IsWindows() ? ToPosix(AppContext.BaseDirectory) : Path.GetTempPath(), "openhost-prov-" + Guid.NewGuid().ToString("N"));
    // AppContext.BaseDirectory sits on the same drive as the working directory, unlike %TEMP% on CI.
    private static string ToPosix(string p) => "/" + Path.GetRelativePath(Path.GetPathRoot(Environment.CurrentDirectory)!, p).Replace('\\', '/');
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private (NginxWebServer Web, NginxSettings Settings) Nginx(FakeRunner run)
    {
        var s = new NginxSettings
        {
            Enabled = true, ConfDir = PosixPath.Combine(_root, "conf.d"), LogDir = "/var/log/nginx", MainConfig = PosixPath.Combine(_root, "nginx.conf"),
            PhpVersions = ["8.2", "8.3"], PhpPoolDir = PosixPath.Combine(_root, "php", "{v}"), PhpSocketDir = "/run/php",
        };
        return (new NginxWebServer(s, new OsSettings { HostingRoot = "/var/www/openhost" }, run), s);
    }

    private static WebSiteSpec Site(string? php = "8.3") =>
        new("a1b2c3d4e5f60718", "oh0123456789ab", ["example.vn", "www.example.vn"], php, true, "/var/www/openhost/oh0123456789ab/example.vn/public_html");

    [Fact]
    public void Waf_modes_render_modsecurity_directives()
    {
        Assert.DoesNotContain("modsecurity", NginxWebServer.RenderServerBlock(Site(), null, "/var/log/nginx"));
        var on = NginxWebServer.RenderServerBlock(Site() with { Waf = "on" }, null, "/var/log/nginx");
        Assert.Contains("modsecurity on;", on);
        Assert.DoesNotContain("DetectionOnly", on);
        var detect = NginxWebServer.RenderServerBlock(Site() with { Waf = "detect" }, null, "/var/log/nginx");
        Assert.Contains("modsecurity on;", detect);
        Assert.Contains("modsecurity_rules 'SecRuleEngine DetectionOnly';", detect);
        Assert.Contains(".error.log info;", detect);
        Assert.DoesNotContain(".error.log info;", on);
    }

    [Fact]
    public async Task Waf_rules_are_loaded_once_and_rolled_back_when_nginx_rejects_them()
    {
        var run = new FakeRunner();
        var (web, s) = Nginx(run);
        await Assert.ThrowsAsync<InvalidOperationException>(() => web.ApplySiteAsync(Site(null) with { Waf = "on" }, CancellationToken.None)); // WAF not enabled

        var setup = PosixPath.Combine(_root, "crs-setup.conf");
        Directory.CreateDirectory(_root);
        File.WriteAllText(setup, "# crs setup");
        s.Waf = new WafSettings
        {
            Enabled = true, RulesFile = PosixPath.Combine(_root, "openhost-waf.conf"),
            CrsIncludes = [setup, PosixPath.Combine(_root, "missing-exclusions.conf"), "/usr/share/modsecurity-crs/rules/*.conf"],
        };
        await web.ApplySiteAsync(Site(null) with { Waf = "on" }, CancellationToken.None);
        var rules = File.ReadAllText(s.Waf.RulesFile);
        Assert.Contains($"Include {setup}", rules);
        Assert.Contains("Include /usr/share/modsecurity-crs/rules/*.conf", rules);
        Assert.DoesNotContain("missing-exclusions", rules); // libmodsecurity has no IncludeOptional
        Assert.DoesNotContain("IncludeOptional", rules);
        Assert.Contains($"modsecurity_rules_file {s.Waf.RulesFile};", File.ReadAllText(web.WafHttpConf));
        Assert.Contains("modsecurity on;", File.ReadAllText(web.ConfPath("a1b2c3d4e5f60718")));

        // A broken module install: nginx -t fails, so both WAF files are restored (here: removed).
        File.Delete(s.Waf.RulesFile); File.Delete(web.WafHttpConf);
        var failing = new FakeRunner((file, args) => file == "nginx" && args.Contains("-t"));
        var (web2, s2) = Nginx(failing);
        s2.Waf = s.Waf;
        await Assert.ThrowsAsync<InvalidOperationException>(() => web2.ApplySiteAsync(Site(null) with { Waf = "detect", SiteId = "b1b2c3d4e5f60718" }, CancellationToken.None));
        Assert.False(File.Exists(s.Waf.RulesFile));
        Assert.False(File.Exists(web2.WafHttpConf));
    }

    [Fact]
    public void Php_site_renders_server_block_and_pool()
    {
        var conf = NginxWebServer.RenderServerBlock(Site(), "/run/php/openhost-a1b2c3d4e5f60718.sock", "/var/log/nginx");
        Assert.Contains("server_name example.vn www.example.vn;", conf);
        Assert.Contains("fastcgi_pass unix:/run/php/openhost-a1b2c3d4e5f60718.sock;", conf);
        Assert.DoesNotContain("443", conf);

        var pool = NginxWebServer.RenderPool(Site(), "/run/php/x.sock", "www-data");
        Assert.Contains("user = oh0123456789ab", pool);
        Assert.Contains("open_basedir] = /var/www/openhost/oh0123456789ab/example.vn/:/var/www/openhost/oh0123456789ab/tmp/", pool);
        Assert.Contains("session.save_path] = /var/www/openhost/oh0123456789ab/tmp", pool);
        Assert.DoesNotContain(":/tmp/", pool);
    }

    [Fact]
    public void Tls_with_force_https_redirects_port_80()
    {
        var conf = NginxWebServer.RenderServerBlock(Site() with { TlsCertificatePath = "/etc/le/full.pem", TlsKeyPath = "/etc/le/key.pem", ForceHttps = true }, null, "/var/log/nginx");
        Assert.Contains("return 301 https://$host$request_uri;", conf);
        Assert.Contains("listen 443 ssl http2;", conf);
        Assert.Contains("ssl_certificate /etc/le/full.pem;", conf);
    }

    [Fact]
    public void Suspended_site_returns_403()
    {
        var conf = NginxWebServer.RenderServerBlock(Site() with { Enabled = false }, null, "/var/log/nginx");
        Assert.Contains("return 403", conf);
        Assert.DoesNotContain("fastcgi_pass", conf);
    }

    [Fact]
    public async Task Failed_nginx_test_restores_previous_config()
    {
        var run = new FakeRunner();
        var (web, s) = Nginx(run);
        await web.ApplySiteAsync(Site(), CancellationToken.None);
        var path = Path.Combine(s.ConfDir, "openhost-a1b2c3d4e5f60718.conf");
        var good = File.ReadAllText(path);

        var failing = new FakeRunner((file, args) => file == "nginx" && args.Contains("-t"));
        var (web2, _) = Nginx(failing);
        await Assert.ThrowsAsync<InvalidOperationException>(() => web2.ApplySiteAsync(Site() with { Domains = ["example.vn", "new.example.vn"] }, CancellationToken.None));
        Assert.Equal(good, File.ReadAllText(path));
        Assert.DoesNotContain(failing.Calls, c => c.Args.Contains("reload"));
    }

    [Fact]
    public async Task Switching_php_version_removes_the_old_pool()
    {
        var run = new FakeRunner();
        var (web, s) = Nginx(run);
        await web.ApplySiteAsync(Site("8.2"), CancellationToken.None);
        Assert.True(File.Exists(PosixPath.Combine(_root, "php", "8.2", "openhost-a1b2c3d4e5f60718.conf")));
        await web.ApplySiteAsync(Site("8.3"), CancellationToken.None);
        Assert.False(File.Exists(PosixPath.Combine(_root, "php", "8.2", "openhost-a1b2c3d4e5f60718.conf")));
        Assert.True(File.Exists(PosixPath.Combine(_root, "php", "8.3", "openhost-a1b2c3d4e5f60718.conf")));
        await Assert.ThrowsAsync<ArgumentException>(() => web.ApplySiteAsync(Site("7.4"), CancellationToken.None));
    }

    [Theory]
    [InlineData("example.vn; include /etc/passwd")]
    [InlineData("exa mple.vn")]
    [InlineData("-bad.vn")]
    public async Task Hostile_domains_are_rejected(string domain)
    {
        var (web, _) = Nginx(new FakeRunner());
        await Assert.ThrowsAsync<ArgumentException>(() => web.ApplySiteAsync(Site() with { Domains = [domain] }, CancellationToken.None));
    }

    [Fact]
    public async Task MariaDb_sends_sql_on_stdin_and_rejects_bad_names()
    {
        var run = new FakeRunner();
        var db = new MariaDbServer(new MariaDbSettings { Enabled = true }, run);
        await db.CreateDatabaseAsync("oh01_wp", CancellationToken.None);
        await db.CreateOrUpdateUserAsync("oh01_wp", "S3cure-pass-123", ["oh01_wp"], [], CancellationToken.None);
        Assert.All(run.Calls, c => Assert.DoesNotContain(c.Args, a => a.Contains("S3cure")));
        Assert.Contains("CREATE DATABASE IF NOT EXISTS `oh01_wp`", run.Calls[0].Stdin);
        Assert.Contains("'oh01_wp'@'localhost' IDENTIFIED BY 'S3cure-pass-123'", run.Calls[2].Stdin);
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateDatabaseAsync("x`; DROP DATABASE mysql; --", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateOrUpdateUserAsync("oh01_wp", "pa'ss-word-123", [], [], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateOrUpdateUserAsync("oh01_wp", "S3cure-pass-123", ["oh01_wp"], ["%"], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateOrUpdateUserAsync("oh01_wp", "S3cure-pass-123", ["oh01_wp"], ["1.2.3.4' OR '1"], CancellationToken.None));
    }

    [Fact]
    public async Task MariaDb_moves_access_to_the_web_servers_hosts()
    {
        // The user exists for localhost (site used to be on this server); now the site lives on 10.0.0.5.
        var run = new FakeRunner(output: (_, _, sql) => sql?.StartsWith("SELECT Host") == true ? "localhost\n" : "");
        var db = new MariaDbServer(new MariaDbSettings { Enabled = true }, run);
        await db.CreateOrUpdateUserAsync("oh01_wp", "S3cure-pass-123", ["oh01_wp"], ["10.0.0.5", "2001:db8::5"], CancellationToken.None);
        var sql = run.Calls.Last().Stdin!;
        Assert.Contains("DROP USER IF EXISTS 'oh01_wp'@'localhost'", sql);
        Assert.Contains("GRANT ALL PRIVILEGES ON `oh01_wp`.* TO 'oh01_wp'@'10.0.0.5'", sql);
        Assert.Contains("'oh01_wp'@'2001:db8::5'", sql);

        await db.DeleteUserAsync("oh01_wp", CancellationToken.None);
        Assert.Contains("DROP USER IF EXISTS 'oh01_wp'@'localhost'", run.Calls.Last().Stdin);
    }

    [Fact]
    public async Task PureFtpd_passes_password_on_stdin()
    {
        var run = new FakeRunner((file, args) => args.Count > 0 && args[0] == "show"); // account does not exist yet
        var os = new LinuxOsManager(new OsSettings { HostingRoot = PosixPath.Combine(_root, "www") }, run);
        var ftp = new PureFtpdServer(new PureFtpdSettings { Enabled = true }, os, run);
        await ftp.ApplyAccountAsync("oh0123_dev", "S3cure-pass-123", PosixPath.Combine(_root, "www", "oh0123456789ab", "site"), "oh0123456789ab", CancellationToken.None);
        var add = run.Calls.Single(c => c.File == "pure-pw" && c.Args[0] == "useradd");
        Assert.Equal("S3cure-pass-123\nS3cure-pass-123\n", add.Stdin);
        Assert.DoesNotContain(add.Args, a => a.Contains("S3cure"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ftp.ApplyAccountAsync("oh0123_dev", "S3cure-pass-123", "/etc", "oh0123456789ab", CancellationToken.None));
    }

    [Theory]
    [InlineData("@", "zone.vn.")]
    [InlineData("www", "www.zone.vn.")]
    [InlineData("www.zone.vn", "www.zone.vn.")]
    [InlineData("_dmarc", "_dmarc.zone.vn.")]
    [InlineData("*", "*.zone.vn.")]
    public void PowerDns_names_are_made_absolute(string name, string expected) => Assert.Equal(expected, PowerDnsServer.Fqdn("zone.vn", name));

    [Fact]
    public void PowerDns_content_is_normalised()
    {
        Assert.Equal("10 mail.zone.vn.", PowerDnsServer.Content("zone.vn", new DnsRecordSpec("@", "MX", "mail.zone.vn", 3600, 10)));
        Assert.Equal("\"v=spf1 -all\"", PowerDnsServer.Content("zone.vn", new DnsRecordSpec("@", "TXT", "v=spf1 -all", 3600)));
        Assert.Throws<ArgumentException>(() => PowerDnsServer.Content("zone.vn", new DnsRecordSpec("@", "A", "not-an-ip", 3600)));
        Assert.Throws<ArgumentException>(() => PowerDnsServer.Fqdn("zone.vn", "bad name"));
        Assert.Equal("zone.vn.", PowerDnsServer.Content("zone.vn", new DnsRecordSpec("www", "CNAME", "@", 3600)));
        Assert.Equal("10 mail.zone.vn.", PowerDnsServer.Content("zone.vn", new DnsRecordSpec("@", "MX", "mail", 3600, 10)));
        Assert.Equal("ghs.google.com.", PowerDnsServer.Content("zone.vn", new DnsRecordSpec("x", "CNAME", "ghs.google.com.", 3600)));
        Assert.Throws<ArgumentException>(() => PowerDnsServer.ToRrSets("zone.vn", [new DnsRecordSpec("@", "NS", "ns.evil.com", 3600)]));
    }

    [Theory]
    [InlineData("a/b/c", true)]
    [InlineData("../etc", false)]
    [InlineData("a/../../etc", false)]
    [InlineData("/etc", false)]
    public void Sub_paths(string p, bool ok) => Assert.Equal(ok, Names.IsSafeSubPath(p));
}

public class PosixPathTests
{
    [Fact]
    public void Posix_paths_ignore_host_os()
    {
        Assert.Equal("/var/www/a/b", OpenHost.Providers.Linux.PosixPath.Combine("/var/www", "a", "b"));
        Assert.Equal("/var/www/b", OpenHost.Providers.Linux.PosixPath.Normalize("/var/www/a/../b/."));
        Assert.Equal("/var/www", OpenHost.Providers.Linux.PosixPath.Directory("/var/www/a"));
    }
}
