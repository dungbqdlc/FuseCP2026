using OpenHost.Providers;
using OpenHost.Providers.Windows;

namespace OpenHost.Tests;

/// <summary>
/// The Windows providers only issue commands (appcmd, icacls, sqlcmd, PowerShell), so they are tested on any OS
/// by checking what they would run. Real IIS/SQL Server runs need a Windows host.
/// </summary>
public class WindowsProviderTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "openhost-win-" + Guid.NewGuid().ToString("N"));
    // Backslash paths below this root become oddly named entries inside _tmp on Linux; Dispose removes them.
    private string Root => Path.Combine(_tmp, "r");
    public WindowsProviderTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private const string User = "oh0123456789ab";
    private const string SiteId = "a1b2c3d4e5f60718";
    private const string Php = @"C:\PHP\8.3\php-cgi.exe";

    private (IisWebServer Web, WindowsOsManager Os) Iis(FakeRunner run)
    {
        var os = new WindowsOsManager(new WinOsSettings { HostingRoot = Root }, run);
        var web = new IisWebServer(new IisSettings { Enabled = true, PhpVersions = new() { ["8.3"] = Php } }, os, run);
        return (web, os);
    }

    private WebSiteSpec Site(IisWebServer web, bool enabled = true, string? php = "8.3") =>
        new(SiteId, User, ["example.vn", "www.example.vn"], php, enabled, web.DocumentRootFor(User, "example.vn"));

    private static string[] AppCmd(FakeRunner run, string verb, string noun) =>
        run.Calls.Where(c => c.File.EndsWith("appcmd.exe") && c.Args.Length > 1 && c.Args[0] == verb && c.Args[1] == noun).SelectMany(c => c.Args).ToArray();

    [Fact]
    public async Task Iis_creates_isolated_pool_site_and_php_handler()
    {
        // Nothing exists yet: every "list" fails.
        var run = new FakeRunner((file, args) => args.Count > 0 && args[0] == "list");
        var (web, _) = Iis(run);
        var site = Site(web);
        Assert.EndsWith(@"\oh0123456789ab\example.vn\wwwroot", site.DocumentRoot);

        await web.ApplySiteAsync(site, CancellationToken.None);

        Assert.Contains("/name:openhost-a1b2c3d4e5f60718", AppCmd(run, "add", "apppool"));
        Assert.Contains("/processModel.identityType:ApplicationPoolIdentity", AppCmd(run, "set", "apppool"));
        var addSite = AppCmd(run, "add", "site");
        Assert.Contains("/bindings:http/*:80:example.vn,http/*:80:www.example.vn", addSite);
        Assert.Contains($"/physicalPath:{site.DocumentRoot}", addSite);

        // Only this site's pool gets modify rights on its folder.
        var grant = run.Calls.Single(c => c.File == "icacls.exe" && c.Args.Contains(@"IIS AppPool\openhost-a1b2c3d4e5f60718:(OI)(CI)M"));
        Assert.EndsWith(@"\example.vn", grant.Args[0]);

        var config = run.Calls.Where(c => c.Args.Length > 1 && c.Args[0] == "set" && c.Args[1] == "config").Select(c => string.Join(' ', c.Args)).ToList();
        Assert.Contains(config, c => c.Contains("anonymousAuthentication") && c.Contains("/userName: "));
        Assert.Contains(config, c => c.Contains($"/+[fullPath='{Php}']"));
        Assert.Contains(config, c => c.Contains($"/+[@start,name='OpenHost-PHP',path='*.php'") && c.Contains($"scriptProcessor='{Php}'") && c.EndsWith("/commit:apphost"));
        Assert.Contains("/serverAutoStart:true", AppCmd(run, "set", "site"));
    }

    [Fact]
    public async Task Iis_updates_existing_site_and_stops_suspended_ones()
    {
        var run = new FakeRunner(); // every "list" succeeds: site and pool exist
        var (web, _) = Iis(run);
        await web.ApplySiteAsync(Site(web, enabled: false, php: null), CancellationToken.None);

        Assert.Empty(AppCmd(run, "add", "site"));
        Assert.Empty(AppCmd(run, "add", "apppool"));
        Assert.Contains("/bindings:http/*:80:example.vn,http/*:80:www.example.vn", AppCmd(run, "set", "site"));
        Assert.Contains("/serverAutoStart:false", AppCmd(run, "set", "site"));
        Assert.NotEmpty(AppCmd(run, "stop", "site"));
        // Static site: the PHP handler is removed, none added.
        var config = run.Calls.Where(c => c.Args.Length > 1 && c.Args[1] == "config").Select(c => string.Join(' ', c.Args)).ToList();
        Assert.Contains(config, c => c.Contains("/-[name='OpenHost-PHP']"));
        Assert.DoesNotContain(config, c => c.Contains("/+[@start,name='OpenHost-PHP'"));
    }

    [Theory]
    [InlineData("example.vn bad")]
    [InlineData("a'b.vn")]
    [InlineData("x.vn,https/*:443:evil.vn")]
    public async Task Iis_rejects_hostile_domains(string domain)
    {
        var (web, _) = Iis(new FakeRunner());
        var site = Site(web) with { Domains = [domain] };
        await Assert.ThrowsAsync<ArgumentException>(() => web.ApplySiteAsync(site, CancellationToken.None));
    }

    [Fact]
    public async Task Iis_rejects_php_versions_that_are_not_installed_and_roots_outside_home()
    {
        var (web, _) = Iis(new FakeRunner());
        await Assert.ThrowsAsync<ArgumentException>(() => web.ApplySiteAsync(Site(web, php: "5.6"), CancellationToken.None));
        await Assert.ThrowsAsync<NotSupportedException>(() => web.ApplySiteAsync(Site(web) with { Waf = "on" }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => web.ApplySiteAsync(Site(web) with { DocumentRoot = @"C:\Windows\System32" }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => web.ApplySiteAsync(Site(web) with { DocumentRoot = Root + @"\oh0123456789ab\..\other" }, CancellationToken.None));
    }

    [Fact]
    public async Task MsSql_sends_tsql_on_stdin_and_rejects_bad_names()
    {
        var run = new FakeRunner();
        var db = new MsSqlServer(new MsSqlSettings { Enabled = true, Server = @".\SQLEXPRESS" }, run);
        await db.CreateDatabaseAsync("oh01_shop", CancellationToken.None);
        await db.CreateOrUpdateUserAsync("oh01_shop", "S3cure-pass-123", ["oh01_shop"], ["10.0.0.5"], CancellationToken.None);
        await db.DeleteDatabaseAsync("oh01_shop", CancellationToken.None);

        Assert.All(run.Calls, c => Assert.DoesNotContain(c.Args, a => a.Contains("S3cure")));
        Assert.Equal(["-S", @".\SQLEXPRESS", "-E", "-b", "-h", "-1", "-W"], run.Calls[0].Args);
        Assert.Contains("CREATE DATABASE [oh01_shop]", run.Calls[0].Stdin);
        Assert.Contains("CREATE LOGIN [oh01_shop] WITH PASSWORD = N'S3cure-pass-123'", run.Calls[1].Stdin);
        Assert.Contains("ALTER ROLE db_owner ADD MEMBER [oh01_shop]", run.Calls[1].Stdin);
        Assert.Contains("SET SINGLE_USER WITH ROLLBACK IMMEDIATE", run.Calls[2].Stdin);

        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateDatabaseAsync("x]; DROP DATABASE master; --", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateOrUpdateUserAsync("oh01_shop", "pa'ss-word-123", [], [], CancellationToken.None));
    }

    [Fact]
    public async Task IisFtp_creates_local_user_vdir_and_rule_with_password_on_stdin()
    {
        var run = new FakeRunner((file, args) => file.EndsWith("appcmd.exe") && args[0] == "list");
        var winOs = new WinOsSettings { HostingRoot = Root };
        var os = new WindowsOsManager(winOs, run);
        var ftp = new IisFtpServer(new IisFtpSettings { Enabled = true, Root = Path.Combine(_tmp, "ftp") }, new IisSettings(), os, winOs, run);
        var home = os.HomeOf(User) + @"\example.vn";

        await ftp.ApplyAccountAsync("oh0123456789ab_dev", "S3cure-pass-123", home, User, CancellationToken.None);

        Assert.All(run.Calls, c => Assert.DoesNotContain(c.Args, a => a.Contains("S3cure")));
        var ps = run.Calls.Where(c => c.File == "powershell.exe").ToList();
        Assert.Contains(ps, c => c.Args[^1].Contains("New-LocalGroup -Name 'oh0123456789ab'"));
        var newUser = ps.Single(c => c.Args[^1].Contains("New-LocalUser -Name 'oh0123456789ab_dev'"));
        Assert.Equal("-Command", newUser.Args[^2]);
        Assert.Equal("S3cure-pass-123\n", newUser.Stdin); // the password only travels on stdin
        Assert.Contains(run.Calls, c => c.File == "icacls.exe" && c.Args[0] == home && c.Args.Contains("oh0123456789ab_dev:(OI)(CI)M"));
        Assert.Contains("/ftpServer.userIsolation.mode:IsolateAllDirectories", AppCmd(run, "set", "site"));
        Assert.Contains("/path:/LocalUser/oh0123456789ab_dev", AppCmd(run, "add", "vdir"));
        Assert.Contains(run.Calls, c => c.Args.Any(a => a == "/+[accessType='Allow',users='oh0123456789ab_dev',permissions='Read, Write']"));

        // Windows account names stop at 20 characters; folders outside the package are refused.
        await Assert.ThrowsAsync<ArgumentException>(() => ftp.ApplyAccountAsync("oh0123456789ab_toolong", "S3cure-pass-123", home, User, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => ftp.ApplyAccountAsync("oh0123456789ab_dev", "S3cure-pass-123", @"C:\Windows", User, CancellationToken.None));
    }

    [Fact]
    public void WinPath_keeps_backslashes_and_detects_escapes()
    {
        Assert.Equal(@"C:\inetpub\openhost\oh01\site", WinPath.Combine(@"C:\inetpub\openhost\", "oh01", "site"));
        Assert.Equal(@"C:\inetpub\openhost", WinPath.Directory(@"C:\inetpub\openhost\oh01"));
        Assert.True(WinPath.IsInside(@"C:\h\oh01\a", @"C:\h\oh01"));
        Assert.False(WinPath.IsInside(@"C:\h\oh012\a", @"C:\h\oh01"));
        Assert.False(WinPath.IsInside(@"C:\h\oh01\..\oh02", @"C:\h\oh01"));
    }

    private const string Thumb = "0123456789ABCDEF0123456789ABCDEF01234567";

    [Fact]
    public async Task Iis_binds_the_certificate_per_host_name_with_sni()
    {
        // The site exists with an old https binding for a name that was dropped.
        var run = new FakeRunner(null, (f, a, _) => a.Contains("/text:bindings") ? "http/*:80:example.vn,https/*:443:example.vn,https/*:443:old.example.vn" : "");
        var (web, _) = Iis(run);
        await web.ApplySiteAsync(Site(web) with { TlsCertificatePath = WindowsCertificateManager.CertPrefix + Thumb, ForceHttps = true }, CancellationToken.None);

        var set = AppCmd(run, "set", "site");
        Assert.Contains("/bindings:http/*:80:example.vn,http/*:80:www.example.vn,https/*:443:example.vn,https/*:443:www.example.vn", set);
        Assert.Contains("/bindings.[protocol='https',bindingInformation='*:443:www.example.vn'].sslFlags:1", set);
        var adds = run.Calls.Where(c => c.File.EndsWith("netsh.exe") && c.Args[1] == "add").ToList();
        Assert.Equal(2, adds.Count);
        Assert.Contains($"certhash={Thumb}", adds[0].Args);
        Assert.Contains("certstorename=WebHosting", adds[0].Args);
        Assert.Contains("hostnameport=www.example.vn:443", adds[1].Args);
        // The dropped name's http.sys binding is removed.
        Assert.Contains(run.Calls, c => c.File.EndsWith("netsh.exe") && c.Args.SequenceEqual(["http", "delete", "sslcert", "hostnameport=old.example.vn:443"]));
        // ACME tokens (no extension) are served as text.
        Assert.Contains("/+[fileExtension='.',mimeType='text/plain']", AppCmd(run, "set", "config"));
        // No URL Rewrite installed in the test: no redirect rule, the site answers on both.
        Assert.DoesNotContain(run.Calls, c => c.Args.Any(x => x.Contains("OpenHost-HTTPS")));
        Assert.False(web.CanRedirectToHttps);
    }

    [Fact]
    public async Task Iis_adds_the_https_redirect_when_url_rewrite_is_installed()
    {
        var rewrite = Path.Combine(_tmp, "rewrite.dll");
        File.WriteAllText(rewrite, "");
        var run = new FakeRunner();
        var os = new WindowsOsManager(new WinOsSettings { HostingRoot = Root }, run);
        var web = new IisWebServer(new IisSettings { Enabled = true, UrlRewriteModule = rewrite }, os, run);
        await web.ApplySiteAsync(Site(web, php: null) with { TlsCertificatePath = WindowsCertificateManager.CertPrefix + Thumb, ForceHttps = true }, CancellationToken.None);
        var cfg = AppCmd(run, "set", "config");
        Assert.Contains("/+[name='OpenHost-HTTPS',stopProcessing='True']", cfg);
        Assert.Contains("/[name='OpenHost-HTTPS'].action.url:https://{HTTP_HOST}/{R:1}", cfg);
        Assert.Contains(cfg, a => a.Contains("acme-challenge") && a.Contains("negate='True'"));

        // Without TLS the rule is only removed.
        var run2 = new FakeRunner();
        var web2 = new IisWebServer(new IisSettings { Enabled = true, UrlRewriteModule = rewrite }, new WindowsOsManager(new WinOsSettings { HostingRoot = Root }, run2), run2);
        await web2.ApplySiteAsync(Site(web2, php: null) with { ForceHttps = true }, CancellationToken.None);
        Assert.DoesNotContain("/+[name='OpenHost-HTTPS',stopProcessing='True']", AppCmd(run2, "set", "config"));
        Assert.Contains("/-[name='OpenHost-HTTPS']", AppCmd(run2, "set", "config"));
    }

    [Fact]
    public async Task Iis_delete_removes_http_sys_certificate_bindings()
    {
        var run = new FakeRunner(null, (f, a, _) => a.Contains("/text:bindings") ? "http/*:80:example.vn,https/*:443:example.vn" : "");
        var (web, _) = Iis(run);
        await web.DeleteSiteAsync(SiteId, User, CancellationToken.None);
        Assert.Contains(run.Calls, c => c.File.EndsWith("netsh.exe") && c.Args.SequenceEqual(["http", "delete", "sslcert", "hostnameport=example.vn:443"]));
    }

    [Fact]
    public async Task Certificate_state_is_found_only_while_the_certificate_is_in_the_store()
    {
        var store = new MemoryCertStore();
        var settings = new AcmeSettings { DataDir = Path.Combine(_tmp, "acme") };
        var certs = new WindowsCertificateManager(settings, new AcmeClient(settings), store);
        Assert.Null(certs.Find(SiteId, "example.vn"));
        Directory.CreateDirectory(Path.Combine(settings.DataDir, "sites"));
        await File.WriteAllTextAsync(Path.Combine(settings.DataDir, "sites", SiteId + ".json"),
            System.Text.Json.JsonSerializer.Serialize(new SiteCertificateState(SiteId, ["example.vn"], @"C:\x", Thumb, DateTimeOffset.UtcNow.AddDays(80))));
        Assert.Null(certs.Find(SiteId, "example.vn"));
        store.Thumbprints.Add(Thumb);
        Assert.Equal(WindowsCertificateManager.CertPrefix + Thumb, certs.Find(SiteId, "example.vn")!.CertificatePath);
        // Nothing is due for renewal 80 days ahead.
        Assert.Equal(0, await certs.RenewDueAsync((_, _) => Task.CompletedTask, (_, e) => throw e, CancellationToken.None));
        certs.Forget(SiteId);
        Assert.Empty(store.Thumbprints);
        Assert.Null(certs.LoadState(SiteId));
    }

    private sealed class MemoryCertStore : ICertStore
    {
        public HashSet<string> Thumbprints { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Contains(string t) => Thumbprints.Contains(t);
        public void Add(System.Security.Cryptography.X509Certificates.X509Certificate2 c, IEnumerable<System.Security.Cryptography.X509Certificates.X509Certificate2> i) => Thumbprints.Add(c.Thumbprint);
        public void Remove(string t) => Thumbprints.Remove(t);
    }
}
