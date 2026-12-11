using System.Text.Json;
using OpenHost.Agent;
using OpenHost.Agent.Handlers;
using OpenHost.Contracts;
using OpenHost.Contracts.Payloads;
using OpenHost.Providers;
using OpenHost.Providers.Linux;
using OpenHost.Providers.Windows;

namespace OpenHost.Tests;

public class ServerConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "openhost-cfg-" + Guid.NewGuid().ToString("N"));
    public ServerConfigTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static JsonElement Payload(object p) => JsonDocument.Parse(PayloadJson.Serialize(p)).RootElement;

    // Shape of Ubuntu 24.04's nginx.conf (trimmed).
    private const string UbuntuNginx = """
        user www-data;
        worker_processes auto;
        pid /run/nginx.pid;
        include /etc/nginx/modules-enabled/*.conf;

        events {
        	worker_connections 768;
        	# multi_accept on;
        }

        http {
        	sendfile on;
        	# server_tokens off;
        	gzip on;
        	server {
        		listen 8080;
        		client_max_body_size 5m;
        	}
        	include /etc/nginx/conf.d/*.conf;
        }
        """;

    [Fact]
    public void NginxConf_reads_direct_directives_only()
    {
        Assert.Equal("auto", NginxConf.Get(UbuntuNginx, NginxConf.Main, "worker_processes"));
        Assert.Equal("768", NginxConf.Get(UbuntuNginx, NginxConf.Events, "worker_connections"));
        Assert.Equal("on", NginxConf.Get(UbuntuNginx, NginxConf.Http, "gzip"));
        Assert.Null(NginxConf.Get(UbuntuNginx, NginxConf.Http, "server_tokens"));       // commented
        Assert.Null(NginxConf.Get(UbuntuNginx, NginxConf.Http, "client_max_body_size")); // only inside server {}
        Assert.Null(NginxConf.Get(UbuntuNginx, NginxConf.Main, "worker_connections"));  // inside events {}
    }

    [Fact]
    public void NginxConf_sets_replaces_uncomments_inserts_and_removes()
    {
        var t = NginxConf.Set(UbuntuNginx, NginxConf.Events, "worker_connections", "4096");
        t = NginxConf.Set(t, NginxConf.Http, "server_tokens", "off");
        t = NginxConf.Set(t, NginxConf.Http, "client_max_body_size", "256m");
        t = NginxConf.Set(t, NginxConf.Http, "gzip", "");
        t = NginxConf.Set(t, NginxConf.Main, "worker_processes", "4");

        Assert.Equal("4096", NginxConf.Get(t, NginxConf.Events, "worker_connections"));
        Assert.Equal("off", NginxConf.Get(t, NginxConf.Http, "server_tokens"));
        Assert.Equal("256m", NginxConf.Get(t, NginxConf.Http, "client_max_body_size"));
        Assert.Null(NginxConf.Get(t, NginxConf.Http, "gzip"));
        Assert.Equal("4", NginxConf.Get(t, NginxConf.Main, "worker_processes"));
        Assert.Contains("\t\tclient_max_body_size 5m;", t);   // the server block is untouched
        Assert.Contains("\tserver_tokens off;", t);           // un-commented in place, indentation kept
        Assert.Contains("http {\n\tclient_max_body_size 256m;", NginxConf.Set("http {\n\n\tsendfile on;\n}", NginxConf.Http, "client_max_body_size", "256m"));
        Assert.Single(t.Split('\n'), l => l.Contains("worker_processes"));
        Assert.Throws<InvalidOperationException>(() => NginxConf.Set("user x;\n", NginxConf.Http, "gzip", "on"));
    }

    [Fact]
    public void Values_are_validated_per_kind()
    {
        SettingDef D(string kind, long min = 0, long max = int.MaxValue, string[]? opts = null) => new("k", "K", kind, Min: min, Max: max, Options: opts);
        Assert.Equal("64M", ConfigValues.Validate(D(SettingKinds.Size), "64m"));
        Assert.Equal("", ConfigValues.Validate(D(SettingKinds.Size), "  "));
        Assert.Equal("on", ConfigValues.Validate(D(SettingKinds.Bool), "true"));
        Assert.Equal("auto", ConfigValues.Validate(D(SettingKinds.AutoInt, 1, 64), "AUTO"));
        Assert.Equal("30000-30100", ConfigValues.Validate(D(SettingKinds.PortRange), "30000 30100"));
        Assert.Equal("Asia/Ho_Chi_Minh", ConfigValues.Validate(D(SettingKinds.Text), "Asia/Ho_Chi_Minh"));
        foreach (var (kind, bad) in new[]
                 {
                     (SettingKinds.Size, "64M;\ninclude /etc/passwd"), (SettingKinds.Size, "-1"), (SettingKinds.Int, "12a"),
                     (SettingKinds.Text, "a b"), (SettingKinds.Text, "x\"; rm"), (SettingKinds.PortRange, "100-200"),
                     (SettingKinds.PortRange, "40000-30000"), (SettingKinds.Bool, "maybe"), (SettingKinds.Enum, "Other"),
                 })
            Assert.Throws<ArgumentException>(() => ConfigValues.Validate(D(kind, opts: ["A"]), bad));
        Assert.Throws<ArgumentException>(() => ConfigValues.Validate(D(SettingKinds.Int, 10, 20), "21"));
        Assert.Equal("64M", ConfigValues.FromBytes(64L * 1024 * 1024));
        Assert.Equal(30000000, ConfigValues.ToBytes("30000000"));
    }

    [Fact]
    public void IniFile_edits_keep_other_lines()
    {
        var ini = "[PHP]\n; comment\nmemory_limit = 128M\n;date.timezone =\nupload_max_filesize = 2M\nupload_max_filesize = 4M\n";
        Assert.Equal("4M", IniFile.Get(ini, "upload_max_filesize"));
        Assert.Null(IniFile.Get(ini, "date.timezone"));
        var t = IniFile.Set(ini, "upload_max_filesize", "64M");
        t = IniFile.Set(t, "date.timezone", "\"Asia/Ho_Chi_Minh\"");
        t = IniFile.Set(t, "max_input_vars", "5000");
        t = IniFile.Set(t, "memory_limit", "");
        Assert.Equal("64M", IniFile.Get(t, "upload_max_filesize"));
        Assert.Equal("Asia/Ho_Chi_Minh", IniFile.Get(t, "date.timezone"));
        Assert.Equal("5000", IniFile.Get(t, "max_input_vars"));
        Assert.Null(IniFile.Get(t, "memory_limit"));
        Assert.Contains("; comment", t);
        Assert.Equal(1, t.Split('\n').Count(l => l.StartsWith("upload_max_filesize")));
    }

    [Fact]
    public async Task Nginx_configurator_applies_tests_reloads_and_rolls_back()
    {
        var conf = Path.Combine(_dir, "nginx.conf");
        await File.WriteAllTextAsync(conf, UbuntuNginx);
        var settings = new NginxSettings { MainConfig = conf };
        var run = new FakeRunner();
        var c = new NginxConfigurator(settings, run);

        var group = await c.ReadAsync(default);
        Assert.Equal("768", group.Settings.Single(s => s.Key == "worker_connections").Value);
        Assert.Null(group.Settings.Single(s => s.Key == "client_max_body_size").Value);

        await c.ApplyAsync(new Dictionary<string, string> { ["client_max_body_size"] = "128M", ["server_tokens"] = "off" }, default);
        var text = await File.ReadAllTextAsync(conf);
        Assert.Equal("128m", NginxConf.Get(text, NginxConf.Http, "client_max_body_size"));
        Assert.Contains(run.Calls, x => x.File == "nginx" && x.Args.SequenceEqual(["-t"]));
        Assert.Contains(run.Calls, x => x.File == "systemctl" && x.Args.SequenceEqual(["reload", "nginx"]));

        var failing = new NginxConfigurator(settings, new FakeRunner(fail: (f, _) => f == "nginx"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.ApplyAsync(new Dictionary<string, string> { ["keepalive_timeout"] = "5" }, default));
        Assert.Equal(text, await File.ReadAllTextAsync(conf));
    }

    [Fact]
    public async Task PhpIni_configurator_writes_and_restores_on_failed_test()
    {
        var ini = Path.Combine(_dir, "php.ini");
        await File.WriteAllTextAsync(ini, "[PHP]\nmemory_limit = 128M\ndisplay_errors = Off\n");
        var run = new FakeRunner();
        var ok = new PhpIniConfigurator("8.3", ini, ct => run.RunAsync("php-fpm8.3", ["-t"], null, ct), ct => run.RunAsync("systemctl", ["reload", "php8.3-fpm"], null, ct), "note");
        var group = await ok.ReadAsync(default);
        Assert.Equal("128M", group.Settings.Single(s => s.Key == "memory_limit").Value);
        Assert.Equal("off", group.Settings.Single(s => s.Key == "display_errors").Value);

        await ok.ApplyAsync(new Dictionary<string, string> { ["memory_limit"] = "512M", ["date.timezone"] = "Asia/Ho_Chi_Minh", ["opcache.enable"] = "off" }, default);
        var text = await File.ReadAllTextAsync(ini);
        Assert.Contains("memory_limit = 512M", text);
        Assert.Contains("date.timezone = \"Asia/Ho_Chi_Minh\"", text);
        Assert.Contains("opcache.enable = 0", text);
        Assert.Contains(run.Calls, x => x.File == "systemctl");

        var bad = new PhpIniConfigurator("8.3", ini, _ => Task.FromResult(new CommandResult(1, "", "syntax error")), null, "note");
        await Assert.ThrowsAsync<InvalidOperationException>(() => bad.ApplyAsync(new Dictionary<string, string> { ["memory_limit"] = "1G" }, default));
        Assert.Equal(text, await File.ReadAllTextAsync(ini));
    }

    [Fact]
    public async Task PhpIni_configurator_seeds_missing_ini_from_template()
    {
        var ini = Path.Combine(_dir, "win", "php.ini");
        var template = Path.Combine(_dir, "php.ini-production");
        await File.WriteAllTextAsync(template, "[PHP]\nupload_max_filesize = 2M\n");
        var c = new PhpIniConfigurator("8.3", ini, null, null, "note", template);
        Assert.Equal("2M", (await c.ReadAsync(default)).Settings.Single(s => s.Key == "upload_max_filesize").Value);
        await c.ApplyAsync(new Dictionary<string, string> { ["upload_max_filesize"] = "100M" }, default);
        Assert.Contains("upload_max_filesize = 100M", await File.ReadAllTextAsync(ini));
    }

    [Fact]
    public async Task PureFtpd_configurator_writes_option_files_and_restarts()
    {
        var settings = new PureFtpdSettings { ConfDir = Path.Combine(_dir, "ftp") };
        Directory.CreateDirectory(settings.ConfDir);
        await File.WriteAllTextAsync(Path.Combine(settings.ConfDir, "MaxIdleTime"), "15\n");
        var run = new FakeRunner();
        var c = new PureFtpdConfigurator(settings, run);
        await c.ApplyAsync(new Dictionary<string, string> { ["PassivePortRange"] = "30000-30100", ["MaxIdleTime"] = "" }, default);
        Assert.Equal("30000 30100\n", await File.ReadAllTextAsync(Path.Combine(settings.ConfDir, "PassivePortRange")));
        Assert.False(File.Exists(Path.Combine(settings.ConfDir, "MaxIdleTime")));
        Assert.Contains(run.Calls, x => x.File == "systemctl" && x.Args.SequenceEqual(["restart", "pure-ftpd"]));
        var group = await c.ReadAsync(default);
        Assert.Equal("30000-30100", group.Settings.Single(s => s.Key == "PassivePortRange").Value);
    }

    [Fact]
    public async Task MariaDb_configurator_reads_live_values_and_writes_tuning_file()
    {
        var settings = new MariaDbSettings { TuningFile = Path.Combine(_dir, "70-openhost-tuning.cnf") };
        var run = new FakeRunner(output: (f, _, stdin) => stdin?.StartsWith("SHOW GLOBAL VARIABLES") == true
            ? "bind_address\t127.0.0.1\ninnodb_buffer_pool_size\t134217728\nlong_query_time\t10.000000\nmax_connections\t151\nslow_query_log\tOFF\n" : "");
        var c = new MariaDbConfigurator(settings, run);
        var g = await c.ReadAsync(default);
        Assert.Equal("128M", g.Settings.Single(s => s.Key == "innodb_buffer_pool_size").Value);
        Assert.Equal("10", g.Settings.Single(s => s.Key == "long_query_time").Value);
        Assert.Equal("off", g.Settings.Single(s => s.Key == "slow_query_log").Value);

        await c.ApplyAsync(new Dictionary<string, string> { ["max_connections"] = "500", ["slow_query_log"] = "on", ["bind_address"] = "0.0.0.0" }, default);
        var text = await File.ReadAllTextAsync(settings.TuningFile);
        Assert.Contains("[mysqld]", text);
        Assert.Contains("max_connections = 500", text);
        Assert.Contains("slow_query_log = 1", text);
        Assert.Contains(run.Calls, x => x.File == "systemctl" && x.Args.SequenceEqual(["restart", "mariadb"]));

        var failing = new MariaDbConfigurator(settings, new FakeRunner(fail: (f, a) => f == "systemctl"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.ApplyAsync(new Dictionary<string, string> { ["max_connections"] = "900" }, default));
        Assert.Equal(text, await File.ReadAllTextAsync(settings.TuningFile));
    }

    [Fact]
    public async Task Set_handler_validates_everything_first_and_saves_providers()
    {
        var ini = Path.Combine(_dir, "php.ini");
        await File.WriteAllTextAsync(ini, "memory_limit = 128M\n");
        var php = new PhpIniConfigurator("8.3", ini, null, null, "note");
        var config = new ServerConfig([php], _dir);
        var restarts = 0;
        var set = new ConfigSetHandler(config, () => { restarts++; return "systemd"; });

        Assert.Equal(("php-8.3", "opcache.enable"), config.Resolve("php-8.3.opcache.enable") is { } r ? (r.Group.Id, r.Def.Key) : default);
        Assert.False((await set.HandleAsync(Payload(new ServerConfigSet(new() { ["php-8.3.nope"] = "1" })), default)).Success);
        // One bad value: nothing is written.
        var bad = await set.HandleAsync(Payload(new ServerConfigSet(new() { ["php-8.3.memory_limit"] = "256M", ["php-8.3.max_input_vars"] = "x" })), default);
        Assert.False(bad.Success);
        Assert.Equal("memory_limit = 128M\n", await File.ReadAllTextAsync(ini));
        Assert.False((await set.HandleAsync(Payload(new ServerConfigSet(Providers: "{ not json")), default)).Success);
        Assert.False((await set.HandleAsync(Payload(new ServerConfigSet(Providers: "[1]")), default)).Success);

        var ok = await set.HandleAsync(Payload(new ServerConfigSet(new() { ["php-8.3.memory_limit"] = "256M" }, "{ \"mariaDb\": { \"enabled\": true } }")), default);
        Assert.True(ok.Success, ok.Error);
        Assert.Contains("memory_limit = 256M", await File.ReadAllTextAsync(ini));
        Assert.Contains("mariaDb", await File.ReadAllTextAsync(Path.Combine(_dir, "providers.json")));
        Assert.Equal(1, restarts);

        var get = await new ConfigGetHandler(config).HandleAsync(default, default);
        var json = JsonSerializer.Serialize(get.Result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"providers\":", json);
        Assert.Contains("\"php-8.3\"", json);
    }

    [Fact]
    public async Task Iis_configurator_reads_appcmd_xml()
    {
        var xml = new Dictionary<string, string>
        {
            ["system.webServer/security/requestFiltering"] = "<system.webServer><security><requestFiltering><requestLimits maxAllowedContentLength=\"30000000\" /></requestFiltering></security></system.webServer>",
            ["system.applicationHost/applicationPools"] = "<system.applicationHost><applicationPools><applicationPoolDefaults queueLength=\"1000\"><processModel idleTimeout=\"00:20:00\" /><recycling><periodicRestart time=\"1.05:00:00\" /></recycling></applicationPoolDefaults></applicationPools></system.applicationHost>",
            ["system.webServer/urlCompression"] = "<system.webServer><urlCompression doStaticCompression=\"true\" doDynamicCompression=\"false\" /></system.webServer>",
            ["system.webServer/httpErrors"] = "<system.webServer><httpErrors errorMode=\"DetailedLocalOnly\" /></system.webServer>",
            ["system.webServer/fastCgi"] = "<system.webServer><fastCgi><application fullPath=\"C:\\PHP\\8.3\\php-cgi.exe\" activityTimeout=\"30\" requestTimeout=\"90\" instanceMaxRequests=\"200\" maxInstances=\"4\" /></fastCgi></system.webServer>",
        };
        var run = new FakeRunner(output: (f, a, _) => a.Count > 2 && a[0] == "list" ? xml[a[2]["/section:".Length..]] : "");
        var c = new IisConfigurator(new IisSettings { PhpVersions = new() { ["8.3"] = @"C:\PHP\8.3\php-cgi.exe" } }, run);
        var g = await c.ReadAsync(default);
        string? V(string k) => g.Settings.Single(s => s.Key == k).Value;
        Assert.Equal("30000000", V("maxAllowedContentLength"));
        Assert.Equal("20", V("idleTimeout"));
        Assert.Equal("1740", V("periodicRestart"));
        Assert.Equal("on", V("staticCompression"));
        Assert.Equal("90", V("phpRequestTimeout"));

        await c.ApplyAsync(new Dictionary<string, string> { ["maxAllowedContentLength"] = "256M", ["idleTimeout"] = "0" }, default);
        Assert.Contains(run.Calls, x => x.Args.Contains("/requestLimits.maxAllowedContentLength:268435456"));
        Assert.Contains(run.Calls, x => x.Args.Contains("/applicationPoolDefaults.processModel.idleTimeout:00:00:00"));
    }

    [Fact]
    public void Hosting_root_must_be_a_plain_path_and_moves_only_when_the_old_root_is_empty()
    {
        ProviderRegistration.CheckHostingRoot("/data/hosting", null, windows: false);
        ProviderRegistration.CheckHostingRoot(@"D:\Hosting\Web Sites", null, windows: true);
        foreach (var bad in new[] { "data/x", "/data/my sites", "/data/../etc", "/a;b" })
            Assert.Throws<InvalidOperationException>(() => ProviderRegistration.CheckHostingRoot(bad, null, windows: false));
        foreach (var bad in new[] { @"Hosting", @"D:\a\..\b", @"\\server\share" })
            Assert.Throws<InvalidOperationException>(() => ProviderRegistration.CheckHostingRoot(bad, null, windows: true));

        var win = OperatingSystem.IsWindows();
        var oldRoot = Path.Combine(_dir, "old");
        Directory.CreateDirectory(oldRoot);
        var newRoot = win ? @"D:\Hosting" : "/data/hosting";
        ProviderRegistration.CheckHostingRoot(newRoot, oldRoot, win); // empty: allowed
        Directory.CreateDirectory(Path.Combine(oldRoot, "ohacme"));
        ProviderRegistration.CheckHostingRoot(oldRoot + Path.DirectorySeparatorChar, oldRoot, win); // unchanged
        var e = Assert.Throws<InvalidOperationException>(() => ProviderRegistration.CheckHostingRoot(newRoot, oldRoot, win));
        Assert.Contains("Move its folders", e.Message);
    }

    [Fact]
    public void MsSql_service_name_comes_from_local_instances_only()
    {
        Assert.Equal("MSSQL$SQLEXPRESS", MsSqlConfigurator.ServiceName(@".\SQLEXPRESS"));
        Assert.Equal("MSSQLSERVER", MsSqlConfigurator.ServiceName("localhost"));
        Assert.Null(MsSqlConfigurator.ServiceName(@"(localdb)\MSSQLLocalDB"));
        Assert.Null(MsSqlConfigurator.ServiceName("db.example.vn"));
    }
}
