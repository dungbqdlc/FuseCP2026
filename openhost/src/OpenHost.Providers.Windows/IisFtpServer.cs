using OpenHost.Contracts;

namespace OpenHost.Providers.Windows;

/// <summary>
/// IIS FTP: one shared FTP site in "isolate all directories" mode. Each account is a local Windows user
/// whose root is the virtual directory LocalUser\&lt;name&gt;, pointing at its folder in the package; the user
/// gets modify rights on that folder only, and an FTP authorization rule for itself.
/// </summary>
public sealed class IisFtpServer(IisFtpSettings settings, IisSettings iis, WindowsOsManager os, WinOsSettings osSettings, ICommandRunner run) : IFtpServer
{
    /// <summary>Windows local account names are limited to 20 characters.</summary>
    public const int MaxUserLength = 20;

    private Task<CommandResult> AppCmd(CancellationToken ct, params string[] args) => run.RunCheckedAsync(iis.AppCmd, args, ct: ct);
    private Task<CommandResult> AppCmdTry(CancellationToken ct, params string[] args) => run.RunAsync(iis.AppCmd, args, ct: ct);
    private string Site => settings.SiteName;

    /// <summary>"appcmd list vdir X" exits 0 even when nothing matches, so look for the exact identifier in its output.</summary>
    private async Task<bool> VdirExistsAsync(string vdir, CancellationToken ct) =>
        (await AppCmdTry(ct, "list", "vdir", $"/app.name:{Site}/")).StdOut.Contains($"VDIR \"{vdir}\"", StringComparison.OrdinalIgnoreCase);

    internal async Task EnsureSiteAsync(CancellationToken ct)
    {
        if ((await AppCmdTry(ct, "list", "site", Site)).Ok) return;
        Directory.CreateDirectory(WinPath.Combine(settings.Root, "LocalUser"));
        await AppCmd(ct, "add", "site", $"/name:{Site}", $"/bindings:ftp/*:{settings.Port}:", $"/physicalPath:{settings.Root}");
        await AppCmd(ct, "set", "site", $"/site.name:{Site}",
            "/ftpServer.security.authentication.basicAuthentication.enabled:true",
            "/ftpServer.security.authentication.anonymousAuthentication.enabled:false",
            "/ftpServer.userIsolation.mode:IsolateAllDirectories",
            // Allow plain FTP and FTPS; set to SslRequire once a certificate is bound.
            "/ftpServer.security.ssl.controlChannelPolicy:SslAllow",
            "/ftpServer.security.ssl.dataChannelPolicy:SslAllow");
    }

    public async Task ApplyAccountAsync(string username, string password, string homePath, string systemUser, CancellationToken ct)
    {
        Names.Require(Names.IsFtpUser(username) && username.Length <= MaxUserLength, "FTP user (max 20 characters on Windows)");
        Names.Require(Names.IsAcceptablePassword(password), "password");
        if (!WinPath.IsInside(homePath, os.HomeOf(systemUser))) throw new ArgumentException("FTP home must be inside the account's home.");
        await os.EnsureSystemUserAsync(systemUser, ct);
        Directory.CreateDirectory(homePath);
        await EnsureSiteAsync(ct);

        var u = PowerShell.Quote(username);
        await PowerShell.RunAsync(run, osSettings,
            "$p = ConvertTo-SecureString ([Console]::In.ReadLine()) -AsPlainText -Force; " +
            $"if (Get-LocalUser -Name {u} -ErrorAction SilentlyContinue) {{ Set-LocalUser -Name {u} -Password $p }} " +
            $"else {{ New-LocalUser -Name {u} -Password $p -PasswordNeverExpires -UserMayNotChangePassword -Description 'OpenHost FTP' | Out-Null }}",
            ct, stdin: password + "\n");
        await os.GrantModifyAsync(homePath, username, ct);

        var vdir = $"{Site}/LocalUser/{username}";
        if (await VdirExistsAsync(vdir, ct))
            await AppCmd(ct, "set", "vdir", vdir, $"/physicalPath:{homePath}");
        else
            await AppCmd(ct, "add", "vdir", $"/app.name:{Site}/", $"/path:/LocalUser/{username}", $"/physicalPath:{homePath}");

        await AppCmdTry(ct, "set", "config", Site, "/section:system.ftpServer/security/authorization", $"/-[users='{username}']", "/commit:apphost");
        await AppCmd(ct, "set", "config", Site, "/section:system.ftpServer/security/authorization",
            $"/+[accessType='Allow',users='{username}',permissions='Read, Write']", "/commit:apphost");
    }

    public async Task DeleteAccountAsync(string username, CancellationToken ct)
    {
        Names.Require(Names.IsFtpUser(username), "FTP user");
        await AppCmdTry(ct, "set", "config", Site, "/section:system.ftpServer/security/authorization", $"/-[users='{username}']", "/commit:apphost");
        var vdir = $"{Site}/LocalUser/{username}";
        if (await VdirExistsAsync(vdir, ct)) await AppCmd(ct, "delete", "vdir", vdir);
        await PowerShell.RunAsync(run, osSettings, $"Remove-LocalUser -Name {PowerShell.Quote(username)} -ErrorAction SilentlyContinue", ct);
    }
}
