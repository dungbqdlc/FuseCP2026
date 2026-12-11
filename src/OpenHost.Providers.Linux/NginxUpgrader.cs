using System.Text.RegularExpressions;

namespace OpenHost.Providers.Linux;

public sealed record NginxVersionInfo(string PackageManager, string? Running, string? Installed, string? Candidate, bool UpdateAvailable, string[] Packages);
/// <param name="Before">Running nginx version before (e.g. 1.24.0).</param>
/// <param name="PackageBefore">nginx package version before (e.g. 1.24.0-2ubuntu7), changes on distro patch releases too.</param>
public sealed record NginxUpgradeResult(string? Before, string? After, string? PackageBefore, string? PackageAfter, string[] Packages, bool Changed);

/// <summary>
/// Checks for and installs nginx updates from the repositories configured on the server
/// (the distribution's, or nginx.org / a PPA if the admin added one). Upgrades the nginx
/// packages and their dynamic modules together, keeps local config files, tests the config,
/// then restarts nginx so the new binary runs.
/// </summary>
public sealed partial class NginxUpgrader(NginxSettings settings, ICommandRunner run, Func<string, bool>? fileExists = null)
{
    private readonly Func<string, bool> _exists = fileExists ?? File.Exists;

    public string PackageManager => settings.Upgrade.PackageManager switch
    {
        "apt" => "apt",
        "dnf" => "dnf",
        _ => _exists("/usr/bin/apt-get") ? "apt" : "dnf",
    };

    public async Task<NginxVersionInfo> CheckAsync(CancellationToken ct)
    {
        var pm = PackageManager;
        var running = await RunningVersionAsync(ct);
        var packages = await InstalledPackagesAsync(pm, ct);
        string? installed, candidate;
        if (pm == "apt")
        {
            await run.RunCheckedAsync("apt-get", ["update", "-q"], null, ct);
            (installed, candidate) = ParseAptPolicy((await run.RunCheckedAsync("apt-cache", ["policy", "nginx"], null, ct)).StdOut);
        }
        else
        {
            installed = await InstalledVersionAsync(pm, ct);
            var c = await run.RunCheckedAsync("dnf", ["-q", "--refresh", "repoquery", "--latest-limit", "1", "--qf", "%{version}-%{release}", "nginx"], null, ct);
            candidate = c.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        }
        var update = installed is not null && candidate is not null && installed != candidate;
        return new NginxVersionInfo(pm, running, installed, candidate, update, packages);
    }

    public async Task<NginxUpgradeResult> UpgradeAsync(CancellationToken ct)
    {
        var pm = PackageManager;
        var before = await RunningVersionAsync(ct);
        var packageBefore = await InstalledVersionAsync(pm, ct);
        var packages = await InstalledPackagesAsync(pm, ct);
        if (packages.Length == 0) throw new InvalidOperationException("nginx is not installed from a package on this server.");
        if (pm == "apt")
        {
            await run.RunCheckedAsync("apt-get", ["update", "-q"], null, ct);
            // Non-interactive, keep the admin's (and OpenHost's) config files on conffile prompts.
            await run.RunCheckedAsync("env", ["DEBIAN_FRONTEND=noninteractive", "apt-get", "install", "-y", "-q", "--only-upgrade",
                "-o", "Dpkg::Options::=--force-confold", "-o", "Dpkg::Options::=--force-confdef", .. packages], null, ct);
        }
        else
        {
            await run.RunCheckedAsync("dnf", ["-y", "-q", "upgrade", .. packages], null, ct);
        }
        // If the new version rejects the config, nginx keeps serving with the old process; report it.
        var test = await run.RunAsync(settings.TestCommand[0], settings.TestCommand.Skip(1).ToArray(), null, ct);
        if (!test.Ok)
            throw new InvalidOperationException("nginx was upgraded but the config test failed, nginx was not restarted: " + Trim(test.StdErr + test.StdOut));
        await run.RunCheckedAsync(settings.Upgrade.RestartCommand, ct);
        var after = await RunningVersionAsync(ct);
        var packageAfter = await InstalledVersionAsync(pm, ct);
        return new NginxUpgradeResult(before, after, packageBefore, packageAfter, packages, before != after || packageBefore != packageAfter);
    }

    private async Task<string?> InstalledVersionAsync(string pm, CancellationToken ct)
    {
        if (pm == "apt") return ParseAptPolicy((await run.RunAsync("apt-cache", ["policy", "nginx"], null, ct)).StdOut).Installed;
        var q = await run.RunAsync("rpm", ["-q", "--qf", "%{VERSION}-%{RELEASE}", "nginx"], null, ct);
        return q.Ok && q.StdOut.Trim().Length > 0 ? q.StdOut.Trim() : null;
    }

    private async Task<string?> RunningVersionAsync(CancellationToken ct)
    {
        var cmd = settings.Upgrade.VersionCommand;
        var r = await run.RunAsync(cmd[0], cmd.Skip(1).ToArray(), null, ct);
        // "nginx version: nginx/1.24.0 (Ubuntu)" is printed on stderr.
        var m = VersionRe().Match(r.StdErr + "\n" + r.StdOut);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>nginx itself plus installed module/common packages, so they move in lockstep.</summary>
    private async Task<string[]> InstalledPackagesAsync(string pm, CancellationToken ct)
    {
        if (pm == "apt")
        {
            var r = await run.RunAsync("dpkg-query", ["-W", "-f=${Package} ${db:Status-Abbrev}\\n", "nginx", "nginx-*", "libnginx-mod-*"], null, ct);
            return ParseDpkgInstalled(r.StdOut);
        }
        var q = await run.RunAsync("rpm", ["-qa", "--qf", "%{NAME}\\n", "nginx", "nginx-*"], null, ct);
        return q.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsNginxPackage).Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    internal static string[] ParseDpkgInstalled(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ', 2, StringSplitOptions.TrimEntries))
            .Where(p => p.Length == 2 && p[1].StartsWith("ii", StringComparison.Ordinal) && IsNginxPackage(p[0]))
            .Select(p => p[0]).Distinct().Order(StringComparer.Ordinal).ToArray();

    internal static (string? Installed, string? Candidate) ParseAptPolicy(string output)
    {
        string? Field(string name)
        {
            var m = Regex.Match(output, $@"^\s*{name}:\s*(\S+)", RegexOptions.Multiline);
            return m.Success && m.Groups[1].Value != "(none)" ? m.Groups[1].Value : null;
        }
        return (Field("Installed"), Field("Candidate"));
    }

    private static bool IsNginxPackage(string name) => PackageRe().IsMatch(name);

    private static string Trim(string s) { s = s.Trim(); return s.Length > 500 ? s[..500] : s; }

    [GeneratedRegex(@"nginx/(\d+\.\d+\.\d+)")]
    private static partial Regex VersionRe();
    [GeneratedRegex(@"^(nginx|nginx-[a-z0-9.+-]+|libnginx-mod-[a-z0-9.+-]+)$")]
    private static partial Regex PackageRe();
}
