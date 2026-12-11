using System.Globalization;
using OpenHost.Contracts;

namespace OpenHost.Providers.Linux;

/// <summary>Hosting accounts are plain Linux users without a login shell, homes under HostingRoot.</summary>
public sealed class LinuxOsManager(OsSettings settings, ICommandRunner run) : IOsManager
{
    public string HomeOf(string systemUser)
    {
        Names.Require(Names.IsSystemUser(systemUser), "system user");
        return PosixPath.Combine(settings.HostingRoot, systemUser);
    }

    public async Task EnsureSystemUserAsync(string systemUser, CancellationToken ct)
    {
        var home = HomeOf(systemUser);
        if (!(await run.RunAsync("id", ["-u", systemUser], ct: ct)).Ok)
            await run.RunCheckedAsync("useradd", ["--no-create-home", "--home-dir", home, "--shell", settings.NoLoginShell, "--user-group", systemUser], ct: ct);
        Directory.CreateDirectory(settings.HostingRoot);
        Directory.CreateDirectory(home);
        // Owner: the account; group: the web server (read-only); others: nothing.
        await run.RunCheckedAsync("chown", [$"{systemUser}:{settings.WebServerGroup}", home], ct: ct);
        await run.RunCheckedAsync("chmod", ["2750", home], ct: ct);
        // Root: enterable but not listable, so accounts cannot see each other's names.
        await run.RunCheckedAsync("chmod", ["0711", settings.HostingRoot], ct: ct);
        // Private temp and PHP session folder (the PHP pool uses it instead of the shared /tmp).
        var tmp = PosixPath.Combine(home, "tmp");
        Directory.CreateDirectory(tmp);
        await run.RunCheckedAsync("chown", [$"{systemUser}:{systemUser}", tmp], ct: ct);
        await run.RunCheckedAsync("chmod", ["0700", tmp], ct: ct);
    }

    public async Task DeleteSystemUserAsync(string systemUser, CancellationToken ct)
    {
        Names.Require(Names.IsSystemUser(systemUser), "system user");
        if ((await run.RunAsync("id", ["-u", systemUser], ct: ct)).Ok)
            await run.RunCheckedAsync("userdel", [systemUser], ct: ct);
    }

    public async Task EnsureDirectoryAsync(string path, string systemUser, CancellationToken ct)
    {
        var home = HomeOf(systemUser);
        var full = PosixPath.Normalize(path);
        if (!full.StartsWith(home + "/", StringComparison.Ordinal)) throw new ArgumentException("Path must be inside the account's home.");
        if (Directory.Exists(full)) return;
        Directory.CreateDirectory(full);
        // chown every directory created below the home, not only the leaf.
        for (var d = full; d.Length > home.Length; d = PosixPath.Directory(d)!)
            await run.RunCheckedAsync("chown", [$"{systemUser}:{settings.WebServerGroup}", d], ct: ct);
    }

    public async Task WriteOwnedFileAsync(string path, string content, string systemUser, CancellationToken ct)
    {
        var full = PosixPath.Normalize(path);
        if (!full.StartsWith(HomeOf(systemUser) + "/", StringComparison.Ordinal)) throw new ArgumentException("Path must be inside the account's home.");
        await File.WriteAllTextAsync(full, content, ct);
        await run.RunCheckedAsync("chown", [$"{systemUser}:{settings.WebServerGroup}", full], ct: ct);
        await run.RunCheckedAsync("chmod", ["0640", full], ct: ct);
    }

    public async Task<long> GetDirectorySizeBytesAsync(string path, CancellationToken ct)
    {
        if (!Directory.Exists(path)) return 0;
        var res = await run.RunCheckedAsync("du", ["-sb", path], ct: ct);
        return long.Parse(res.StdOut.Split('\t', ' ')[0], CultureInfo.InvariantCulture);
    }
}
