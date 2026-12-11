using OpenHost.Contracts;

namespace OpenHost.Providers.Linux;

/// <summary>
/// Pure-FTPd virtual users (PureDB). Each FTP login maps to the hosting account's Linux user,
/// chrooted to a directory inside its home. Passwords reach pure-pw over stdin.
/// </summary>
public sealed class PureFtpdServer(PureFtpdSettings settings, IOsManager os, ICommandRunner run) : IFtpServer
{
    public async Task ApplyAccountAsync(string username, string password, string homePath, string systemUser, CancellationToken ct)
    {
        Names.Require(Names.IsFtpUser(username), "FTP user");
        Names.Require(Names.IsAcceptablePassword(password), "password");
        var home = os.HomeOf(systemUser);
        var full = PosixPath.Normalize(homePath);
        if (full != home && !full.StartsWith(home + "/", StringComparison.Ordinal)) throw new ArgumentException("FTP home must be inside the account's home.");
        await os.EnsureSystemUserAsync(systemUser, ct);
        if (full != home) await os.EnsureDirectoryAsync(full, systemUser, ct);

        var exists = (await run.RunAsync(settings.PurePw, ["show", username, "-f", settings.PasswdFile], ct: ct)).Ok;
        var twice = password + "\n" + password + "\n";
        if (!exists)
        {
            await run.RunCheckedAsync(settings.PurePw, ["useradd", username, "-u", systemUser, "-g", systemUser, "-d", full, "-f", settings.PasswdFile, "-F", settings.DbFile, "-m"], twice, ct);
        }
        else
        {
            await run.RunCheckedAsync(settings.PurePw, ["usermod", username, "-u", systemUser, "-g", systemUser, "-d", full, "-f", settings.PasswdFile, "-F", settings.DbFile, "-m"], ct: ct);
            await run.RunCheckedAsync(settings.PurePw, ["passwd", username, "-f", settings.PasswdFile, "-F", settings.DbFile, "-m"], twice, ct);
        }
    }

    public async Task DeleteAccountAsync(string username, CancellationToken ct)
    {
        Names.Require(Names.IsFtpUser(username), "FTP user");
        if ((await run.RunAsync(settings.PurePw, ["show", username, "-f", settings.PasswdFile], ct: ct)).Ok)
            await run.RunCheckedAsync(settings.PurePw, ["userdel", username, "-f", settings.PasswdFile, "-F", settings.DbFile, "-m"], ct: ct);
    }
}
