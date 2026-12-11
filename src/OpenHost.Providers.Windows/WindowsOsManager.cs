using OpenHost.Contracts;

namespace OpenHost.Providers.Windows;

/// <summary>
/// A hosting account on Windows is a local group named after the package ("oh..."), owning a home folder
/// whose ACL is cut off from inheritance: only SYSTEM, Administrators, the group and identities granted later
/// (the sites' app pools, FTP users) can enter it. That is what keeps one customer out of another's files.
/// </summary>
public sealed class WindowsOsManager(WinOsSettings settings, ICommandRunner run) : IOsManager
{
    public string HostingRoot => settings.HostingRoot;

    public string HomeOf(string systemUser)
    {
        Names.Require(Names.IsSystemUser(systemUser), "system user");
        return WinPath.Combine(settings.HostingRoot, systemUser);
    }

    public async Task EnsureSystemUserAsync(string systemUser, CancellationToken ct)
    {
        var home = HomeOf(systemUser);
        await PowerShell.RunAsync(run, settings,
            $"if (-not (Get-LocalGroup -Name {PowerShell.Quote(systemUser)} -ErrorAction SilentlyContinue)) " +
            $"{{ New-LocalGroup -Name {PowerShell.Quote(systemUser)} -Description 'OpenHost hosting account' | Out-Null }}", ct);
        Directory.CreateDirectory(home);
        // Root: only SYSTEM and Administrators. A root on another drive (D:\Hosting) would otherwise inherit
        // "Users: create folders" from the drive. App pools and FTP users still pass through it thanks to
        // the default "Bypass traverse checking" right.
        await run.RunCheckedAsync(settings.Icacls, [settings.HostingRoot, "/inheritance:r", "/grant:r",
            "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F"], ct: ct);
        // *S-1-5-18 = SYSTEM, *S-1-5-32-544 = Administrators (SIDs work on every display language).
        await run.RunCheckedAsync(settings.Icacls, [home, "/inheritance:r", "/grant:r",
            "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F", $"{systemUser}:(OI)(CI)M"], ct: ct);
    }

    public async Task DeleteSystemUserAsync(string systemUser, CancellationToken ct)
    {
        Names.Require(Names.IsSystemUser(systemUser), "system user");
        await PowerShell.RunAsync(run, settings,
            $"Remove-LocalGroup -Name {PowerShell.Quote(systemUser)} -ErrorAction SilentlyContinue", ct);
    }

    public Task EnsureDirectoryAsync(string path, string systemUser, CancellationToken ct)
    {
        if (!WinPath.IsInside(path, HomeOf(systemUser)) || path.Equals(HomeOf(systemUser), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Path must be inside the account's home.");
        Directory.CreateDirectory(path); // inherits the home's ACL
        return Task.CompletedTask;
    }

    public async Task WriteOwnedFileAsync(string path, string content, string systemUser, CancellationToken ct)
    {
        if (!WinPath.IsInside(path, HomeOf(systemUser))) throw new ArgumentException("Path must be inside the account's home.");
        await File.WriteAllTextAsync(path, content, ct);
    }

    public Task<long> GetDirectorySizeBytesAsync(string path, CancellationToken ct)
    {
        if (!Directory.Exists(path)) return Task.FromResult(0L);
        var total = new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Sum(f => f.Length);
        return Task.FromResult(total);
    }

    /// <summary>Gives an identity (app pool, FTP user) modify rights on a folder and its contents.</summary>
    internal Task GrantModifyAsync(string path, string identity, CancellationToken ct) =>
        run.RunCheckedAsync(settings.Icacls, [path, "/grant", $"{identity}:(OI)(CI)M"], ct: ct);

    /// <summary>Lets an identity pass through a folder (list it) without rights on the rest of its contents.</summary>
    internal Task GrantTraverseAsync(string path, string identity, CancellationToken ct) =>
        run.RunCheckedAsync(settings.Icacls, [path, "/grant", $"{identity}:(RX)"], ct: ct);

    internal Task RevokeAsync(string path, string identity, CancellationToken ct) =>
        run.RunAsync(settings.Icacls, [path, "/remove:g", identity], ct: ct);
}
