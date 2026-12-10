using System.Diagnostics;
using System.Text.Json;
using OpenHost.Agent.Handlers;
using OpenHost.Contracts;
using OpenHost.Contracts.Payloads;
using OpenHost.Providers;
using OpenHost.Providers.Windows;

namespace OpenHost.Tests;

/// <summary>
/// Runs only on a Windows machine prepared for it (IIS with FTP, admin rights), signalled by
/// OPENHOST_WINDOWS_INTEGRATION=1. The "windows-integration" CI job sets that up; elsewhere these tests are skipped.
/// </summary>
public sealed class WindowsIntegrationFactAttribute : FactAttribute
{
    public WindowsIntegrationFactAttribute(bool needsSqlServer = false, bool needsAcme = false)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("OPENHOST_WINDOWS_INTEGRATION") != "1")
            Skip = "Needs Windows with IIS; set OPENHOST_WINDOWS_INTEGRATION=1.";
        else if (needsSqlServer && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENHOST_MSSQL_SERVER")))
            Skip = "Needs SQL Server; set OPENHOST_MSSQL_SERVER.";
        else if (needsAcme && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENHOST_PEBBLE_DIRECTORY")))
            Skip = "Needs Pebble validating HTTP-01 on port 80; set OPENHOST_PEBBLE_DIRECTORY.";
    }
}

public class WindowsIntegrationTests
{
    private const string Root = @"C:\openhost-ci";
    private const string User = "ohci0000000001";
    private static readonly ICommandRunner Run = new ProcessCommandRunner();
    private static readonly WinOsSettings OsSettings = new() { HostingRoot = Root };

    private static JsonElement Payload(object p) => JsonDocument.Parse(PayloadJson.Serialize(p)).RootElement;

    private static async Task<(int Status, string Body)> GetAsync(string host)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var req = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1/");
        req.Headers.Host = host;
        try
        {
            using var res = await http.SendAsync(req);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException) { return (0, ""); }
    }

    [WindowsIntegrationFact]
    public async Task Iis_serves_a_site_suspends_it_and_deletes_it()
    {
        var os = new WindowsOsManager(OsSettings, Run);
        var web = new IisWebServer(new IisSettings { Enabled = true }, os, Run);
        var apply = new WebSiteApplyHandler(os, web);
        const string siteId = "c1c2c3c4c5c6c7c8";
        string[] domains = ["ci-site.test", "www.ci-site.test"];

        var ok = await apply.HandleAsync(Payload(new WebSiteApply(siteId, User, domains, null, true, false, false)), default);
        Assert.True(ok.Success, ok.Error);
        // Applying twice must be harmless.
        ok = await apply.HandleAsync(Payload(new WebSiteApply(siteId, User, domains, null, true, false, false)), default);
        Assert.True(ok.Success, ok.Error);

        var (status, body) = await GetAsync("www.ci-site.test");
        Assert.Equal(200, status);
        Assert.Contains("Website is ready", body);

        ok = await apply.HandleAsync(Payload(new WebSiteApply(siteId, User, domains, null, false, false, false)), default);
        Assert.True(ok.Success, ok.Error);
        Assert.DoesNotContain("Website is ready", (await GetAsync("ci-site.test")).Body);

        var del = await new WebSiteDeleteHandler(os, web).HandleAsync(Payload(new WebSiteDelete(siteId, User, domains[0], true)), default);
        Assert.True(del.Success, del.Error);
        Assert.False((await Run.RunAsync(@"C:\Windows\System32\inetsrv\appcmd.exe", ["list", "site", IisWebServer.NameOf(siteId)])).Ok);
    }

    [WindowsIntegrationFact]
    public async Task IisFtp_account_logs_in_and_uploads_into_its_folder()
    {
        var os = new WindowsOsManager(OsSettings, Run);
        var ftp = new IisFtpServer(new IisFtpSettings { Enabled = true, Port = 2121, Root = @"C:\openhost-ci-ftp" }, new IisSettings(), os, OsSettings, Run);
        var handler = new FtpApplyHandler(os, ftp);
        const string user = "ohci0000000001_f";
        const string password = "Ci-ftp-pass-2026";

        var ok = await handler.HandleAsync(Payload(new FtpAccountApply(user, password, User, "ftp-site")), default);
        Assert.True(ok.Success, ok.Error);

        var file = Path.Combine(Path.GetTempPath(), "openhost-ftp-upload.txt");
        await File.WriteAllTextAsync(file, "hello from ftp");
        var curl = await Run.RunAsync("curl.exe", ["-sS", "--user", $"{user}:{password}", "-T", file, "ftp://127.0.0.1:2121/"]);
        Assert.True(curl.Ok, curl.StdErr);
        Assert.Equal("hello from ftp", await File.ReadAllTextAsync(Path.Combine(Root, User, "ftp-site", "openhost-ftp-upload.txt")));

        // Wrong password is refused.
        Assert.False((await Run.RunAsync("curl.exe", ["-sS", "--user", $"{user}:wrong-password-1", "ftp://127.0.0.1:2121/"])).Ok);

        var del = await new FtpDeleteHandler(ftp).HandleAsync(Payload(new FtpAccountDelete(user)), default);
        Assert.True(del.Success, del.Error);
        Assert.False((await Run.RunAsync("curl.exe", ["-sS", "--user", $"{user}:{password}", "ftp://127.0.0.1:2121/"])).Ok);
    }

    [WindowsIntegrationFact(needsSqlServer: true)]
    public async Task MsSql_creates_database_and_owner_login_then_drops_them()
    {
        var server = Environment.GetEnvironmentVariable("OPENHOST_MSSQL_SERVER")!;
        var db = new MsSqlServer(new MsSqlSettings { Enabled = true, Server = server }, Run);
        var create = new DbCreateHandler(db, JobTypes.DbMsSqlCreate);
        const string name = "ohci0000000001_app";

        var ok = await create.HandleAsync(Payload(new DbCreate(name, name, "Ci-Sql-Pass-2026!")), default);
        Assert.True(ok.Success, ok.Error);
        ok = await create.HandleAsync(Payload(new DbCreate(name, name, "Ci-Sql-Pass-2026?")), default); // idempotent + new password
        Assert.True(ok.Success, ok.Error);

        async Task<string> Scalar(string sql) =>
            (await Run.RunCheckedAsync("sqlcmd", ["-S", server, "-E", "-b", "-h", "-1", "-W", "-Q", "SET NOCOUNT ON; " + sql])).StdOut.Trim();
        // sqlcmd prints "Changed database context..." before the value; the value is the last line.
        Assert.Equal("1", (await Scalar($"USE [{name}]; SELECT IS_ROLEMEMBER('db_owner', N'{name}')")).Split('\n').Last().Trim());

        var del = await new DbDeleteHandler(db, JobTypes.DbMsSqlDelete).HandleAsync(Payload(new DbDelete(name, name)), default);
        Assert.True(del.Success, del.Error);
        Assert.Equal("0", await Scalar($"SELECT CASE WHEN DB_ID(N'{name}') IS NULL AND SUSER_ID(N'{name}') IS NULL THEN 0 ELSE 1 END"));
    }

    /// <summary>The certificate IIS presents for a host name (SNI) on 127.0.0.1:443, and the response status.</summary>
    private static async Task<(string? Thumbprint, int Status)> HttpsAsync(string host, string path = "/")
    {
        string? thumb = null;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = async (ctx, ct) =>
            {
                var s = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                await s.ConnectAsync(System.Net.IPAddress.Loopback, ctx.DnsEndPoint.Port, ct);
                return new System.Net.Sockets.NetworkStream(s, ownsSocket: true);
            },
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) => { thumb = (cert as System.Security.Cryptography.X509Certificates.X509Certificate2)?.Thumbprint ?? cert?.GetCertHashString(); return true; };
        using var http = new HttpClient(handler);
        using var res = await http.GetAsync($"https://{host}{path}");
        return (thumb, (int)res.StatusCode);
    }

    [WindowsIntegrationFact(needsAcme: true)]
    public async Task LetsEncrypt_issues_binds_redirects_renews_and_cleans_up_on_iis()
    {
        var os = new WindowsOsManager(OsSettings, Run);
        var iisSettings = new IisSettings { Enabled = true };
        var web = new IisWebServer(iisSettings, os, Run);
        var acmeSettings = new AcmeSettings { Enabled = true, DirectoryUrl = Environment.GetEnvironmentVariable("OPENHOST_PEBBLE_DIRECTORY"), DataDir = @"C:\openhost-ci-acme" };
        var store = new LocalMachineCertStore(iisSettings.CertificateStore);
        var certs = new WindowsCertificateManager(acmeSettings, new AcmeClient(acmeSettings, AcmeClientTests.PebbleHttp()), store);
        const string siteId = "d1d2d3d4d5d6d7d8";
        string[] domains = ["ssl-ci.test", "www.ssl-ci.test"];

        var apply = new WebSiteApplyHandler(os, web, certs);
        var ok = await apply.HandleAsync(Payload(new WebSiteApply(siteId, User, domains, null, true, false, false)), default);
        Assert.True(ok.Success, ok.Error);

        // Issue: HTTP-01 is checked by Pebble against this IIS site on port 80.
        ok = await new SslIssueHandler(os, web, certs).HandleAsync(Payload(new WebSslIssue(siteId, User, domains, null, true)), default);
        Assert.True(ok.Success, ok.Error);
        var state = certs.LoadState(siteId)!;
        Assert.True(store.Contains(state.Thumbprint));
        foreach (var d in domains)
        {
            var (thumb, status) = await HttpsAsync(d);
            Assert.Equal(state.Thumbprint, thumb, ignoreCase: true);
            Assert.Equal(200, status);
        }
        // The challenge file is gone afterwards.
        Assert.Empty(Directory.GetFiles(System.IO.Path.Combine(web.DocumentRootFor(User, domains[0]), ".well-known", "acme-challenge")));

        // Force HTTPS, when URL Rewrite is installed.
        if (web.CanRedirectToHttps)
        {
            var (status, _) = await GetAsync("ssl-ci.test");
            Assert.Equal(301, status);
        }

        // Re-applying the site (e.g. PHP change) keeps the certificate bound.
        ok = await apply.HandleAsync(Payload(new WebSiteApply(siteId, User, domains, null, true, true, true)), default);
        Assert.True(ok.Success, ok.Error);
        Assert.Equal(state.Thumbprint, (await HttpsAsync("ssl-ci.test")).Thumbprint, ignoreCase: true);

        // Renewal: treat every certificate as due.
        acmeSettings.RenewDaysBefore = 100000;
        var renewed = await certs.RenewDueAsync((st, ct) => web.BindCertificateAsync(st.SiteId, st.Domains, st.Thumbprint, ct), (_, e) => throw e, default);
        Assert.Equal(1, renewed);
        var newState = certs.LoadState(siteId)!;
        Assert.NotEqual(state.Thumbprint, newState.Thumbprint);
        Assert.Equal(newState.Thumbprint, (await HttpsAsync("www.ssl-ci.test")).Thumbprint, ignoreCase: true);
        Assert.False(store.Contains(state.Thumbprint)); // the replaced certificate is removed
        acmeSettings.RenewDaysBefore = 30;

        // Delete: site, http.sys bindings and certificate go away.
        var del = await new WebSiteDeleteHandler(os, web, certs).HandleAsync(Payload(new WebSiteDelete(siteId, User, domains[0], true)), default);
        Assert.True(del.Success, del.Error);
        Assert.False(store.Contains(newState.Thumbprint));
        var sslcert = await Run.RunAsync(@"C:\Windows\System32\netsh.exe", ["http", "show", "sslcert", "hostnameport=ssl-ci.test:443"]);
        Assert.DoesNotContain(newState.Thumbprint, sslcert.StdOut, StringComparison.OrdinalIgnoreCase);
    }

    [WindowsIntegrationFact]
    public async Task Iis_and_ftp_settings_are_read_and_changed_with_appcmd()
    {
        var iis = new IisSettings { Enabled = true };
        var c = new IisConfigurator(iis, Run);
        var before = await c.ReadAsync(default);
        Assert.Null(before.Error);
        var original = before.Settings.Single(x => x.Key == "maxAllowedContentLength").Value;
        Assert.NotNull(original);
        try
        {
            await c.ApplyAsync(new Dictionary<string, string> { ["maxAllowedContentLength"] = "256M", ["idleTimeout"] = "45", ["errorMode"] = "Custom" }, default);
            var after = await c.ReadAsync(default);
            Assert.Equal("256M", after.Settings.Single(x => x.Key == "maxAllowedContentLength").Value);
            Assert.Equal("45", after.Settings.Single(x => x.Key == "idleTimeout").Value);
            Assert.Equal("Custom", after.Settings.Single(x => x.Key == "errorMode").Value);
        }
        finally
        {
            await c.ApplyAsync(new Dictionary<string, string> { ["maxAllowedContentLength"] = "", ["idleTimeout"] = "", ["errorMode"] = "" }, default);
        }

        var ftp = new IisFtpConfigurator(new IisFtpSettings { Enabled = true }, iis, Run);
        await ftp.ApplyAsync(new Dictionary<string, string> { ["passivePortRange"] = "30000-30100" }, default);
        Assert.Equal("30000-30100", (await ftp.ReadAsync(default)).Settings.Single(x => x.Key == "passivePortRange").Value);
        await ftp.ApplyAsync(new Dictionary<string, string> { ["passivePortRange"] = "" }, default);
    }

    [WindowsIntegrationFact(needsSqlServer: true)]
    public async Task MsSql_settings_are_read_and_changed_with_sp_configure()
    {
        var c = new MsSqlConfigurator(new MsSqlSettings { Enabled = true, Server = Environment.GetEnvironmentVariable("OPENHOST_MSSQL_SERVER")! }, Run);
        var before = await c.ReadAsync(default);
        Assert.Null(before.Error);
        Assert.NotNull(before.Settings.Single(x => x.Key == "costThreshold").Value);
        try
        {
            await c.ApplyAsync(new Dictionary<string, string> { ["costThreshold"] = "40", ["optimizeAdHoc"] = "on" }, default);
            var after = await c.ReadAsync(default);
            Assert.Equal("40", after.Settings.Single(x => x.Key == "costThreshold").Value);
            Assert.Equal("on", after.Settings.Single(x => x.Key == "optimizeAdHoc").Value);
        }
        finally
        {
            await c.ApplyAsync(new Dictionary<string, string> { ["costThreshold"] = "", ["optimizeAdHoc"] = "" }, default);
        }
    }
}
