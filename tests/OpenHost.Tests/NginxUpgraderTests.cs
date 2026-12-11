using OpenHost.Providers;
using OpenHost.Providers.Linux;

namespace OpenHost.Tests;

public class NginxUpgraderTests
{
    private const string Dpkg = "nginx ii \nnginx-common ii \nlibnginx-mod-http-modsecurity ii \nlibnginx-mod-stream rc \nnginx-doc un \n";
    private const string Policy = "nginx:\n  Installed: 1.24.0-2ubuntu7.5\n  Candidate: 1.24.0-2ubuntu7.6\n  Version table:\n";

    private static FakeRunner Runner(Func<string, IReadOnlyList<string>, bool>? fail = null) =>
        new(fail, (file, args, _) => (file, args.FirstOrDefault()) switch
        {
            ("dpkg-query", _) => Dpkg,
            ("apt-cache", _) => Policy,
            _ => "",
        });

    [Fact]
    public void Parses_dpkg_and_apt_policy()
    {
        Assert.Equal(["libnginx-mod-http-modsecurity", "nginx", "nginx-common"], NginxUpgrader.ParseDpkgInstalled(Dpkg));
        Assert.Equal(("1.24.0-2ubuntu7.5", "1.24.0-2ubuntu7.6"), NginxUpgrader.ParseAptPolicy(Policy));
        Assert.Equal(("1.0", null), NginxUpgrader.ParseAptPolicy("  Installed: 1.0\n  Candidate: (none)\n"));
    }

    [Fact]
    public async Task Check_reports_an_available_update()
    {
        var run = Runner();
        var info = await new NginxUpgrader(new NginxSettings(), run, _ => true).CheckAsync(CancellationToken.None);
        Assert.Equal("apt", info.PackageManager);
        Assert.True(info.UpdateAvailable);
        Assert.Equal("1.24.0-2ubuntu7.6", info.Candidate);
        Assert.Equal(3, info.Packages.Length);
    }

    [Fact]
    public async Task Upgrade_moves_nginx_and_modules_together_keeps_config_and_restarts()
    {
        var run = Runner();
        var s = new NginxSettings { Upgrade = new NginxUpgradeSettings { RestartCommand = ["service", "nginx", "restart"] } };
        await new NginxUpgrader(s, run, _ => true).UpgradeAsync(CancellationToken.None);
        var install = run.Calls.Single(c => c.File == "env");
        Assert.Contains("--only-upgrade", install.Args);
        Assert.Contains("Dpkg::Options::=--force-confold", install.Args);
        Assert.Equal(["libnginx-mod-http-modsecurity", "nginx", "nginx-common"], install.Args[^3..]);
        var order = run.Calls.Select(c => c.File).ToList();
        Assert.True(order.IndexOf("env") < order.IndexOf("nginx", order.IndexOf("env")));
        Assert.Contains(run.Calls, c => c.File == "service" && c.Args.SequenceEqual(["nginx", "restart"]));
    }

    [Fact]
    public async Task Upgrade_does_not_restart_when_the_new_nginx_rejects_the_config()
    {
        var run = Runner(fail: (f, a) => f == "nginx" && a.Contains("-t"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new NginxUpgrader(new NginxSettings(), run, _ => true).UpgradeAsync(CancellationToken.None));
        Assert.Contains("config test failed", ex.Message);
        Assert.DoesNotContain(run.Calls, c => c.File == "systemctl");
    }

    [Fact]
    public async Task Dnf_is_used_where_apt_is_missing()
    {
        var run = new FakeRunner(null, (f, a, _) => f == "rpm" && a[0] == "-qa" ? "nginx\nnginx-mod-stream\nnginx-filesystem\n" : "");
        await new NginxUpgrader(new NginxSettings(), run, _ => false).UpgradeAsync(CancellationToken.None);
        var up = run.Calls.Single(c => c.File == "dnf");
        Assert.Equal(["-y", "-q", "upgrade", "nginx", "nginx-filesystem", "nginx-mod-stream"], up.Args);
    }
}
