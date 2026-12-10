using System.Globalization;
using OpenHost.Contracts;

namespace OpenHost.Providers.Linux;

/// <summary>
/// MariaDB/MySQL through the command-line client run as root (unix-socket auth).
/// SQL goes over stdin. Identifiers and passwords are validated against strict patterns
/// first (no quotes or backslashes are possible), which is what makes the quoting below safe.
/// </summary>
public sealed class MariaDbServer(MariaDbSettings settings, ICommandRunner run) : IDatabaseServer
{
    public string Engine => "mariadb";

    private string Account(string user) => $"'{user}'@'{settings.UserHost}'";

    private Task<CommandResult> Sql(string sql, CancellationToken ct) =>
        run.RunCheckedAsync(settings.Client, settings.ClientArgs, sql, ct);

    public Task CreateDatabaseAsync(string name, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(name), "database name");
        return Sql($"CREATE DATABASE IF NOT EXISTS `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;", ct);
    }

    public Task DeleteDatabaseAsync(string name, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(name), "database name");
        return Sql($"DROP DATABASE IF EXISTS `{name}`;", ct);
    }

    public Task CreateOrUpdateUserAsync(string user, string password, IReadOnlyList<string> databases, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(user), "database user");
        Names.Require(Names.IsAcceptablePassword(password), "password");
        Names.Require(databases.All(Names.IsDbName), "database name");
        var sql = $"CREATE USER IF NOT EXISTS {Account(user)} IDENTIFIED BY '{password}';\n" +
                  $"ALTER USER {Account(user)} IDENTIFIED BY '{password}';\n" +
                  string.Concat(databases.Select(d => $"GRANT ALL PRIVILEGES ON `{d}`.* TO {Account(user)};\n")) +
                  "FLUSH PRIVILEGES;";
        return Sql(sql, ct);
    }

    public Task DeleteUserAsync(string user, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(user), "database user");
        return Sql($"DROP USER IF EXISTS {Account(user)};", ct);
    }

    public async Task<long> GetDatabaseSizeBytesAsync(string name, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(name), "database name");
        var res = await Sql($"SELECT COALESCE(SUM(data_length + index_length), 0) FROM information_schema.tables WHERE table_schema = '{name}';", ct);
        return long.TryParse(res.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
