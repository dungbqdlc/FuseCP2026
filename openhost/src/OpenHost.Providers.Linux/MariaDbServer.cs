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

    private static string Account(string user, string host) => $"'{user}'@'{host}'";

    private async Task<List<string>> HostsOfAsync(string user, CancellationToken ct)
    {
        var res = await Sql($"SELECT Host FROM mysql.user WHERE User = '{user}';", ct);
        return res.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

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

    public async Task CreateOrUpdateUserAsync(string user, string password, IReadOnlyList<string> databases, IReadOnlyList<string> hosts, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(user), "database user");
        Names.Require(Names.IsAcceptablePassword(password), "password");
        Names.Require(databases.All(Names.IsDbName), "database name");
        var wanted = (hosts.Count > 0 ? hosts : [settings.UserHost]).Distinct().ToList();
        Names.Require(wanted.All(h => Names.IsDbHost(h) || h == settings.UserHost), "database host");

        var stale = (await HostsOfAsync(user, ct)).Where(h => !wanted.Contains(h)).ToList();
        var sql = new System.Text.StringBuilder();
        foreach (var h in stale)
            if (Names.IsDbHost(h) || h == "%") sql.Append($"DROP USER IF EXISTS {Account(user, h)};\n");
        foreach (var h in wanted)
        {
            sql.Append($"CREATE USER IF NOT EXISTS {Account(user, h)} IDENTIFIED BY '{password}';\n");
            sql.Append($"ALTER USER {Account(user, h)} IDENTIFIED BY '{password}';\n");
            foreach (var d in databases) sql.Append($"GRANT ALL PRIVILEGES ON `{d}`.* TO {Account(user, h)};\n");
        }
        sql.Append("FLUSH PRIVILEGES;");
        await Sql(sql.ToString(), ct);
    }

    public async Task DeleteUserAsync(string user, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(user), "database user");
        var hosts = await HostsOfAsync(user, ct);
        if (hosts.Count == 0) return;
        await Sql(string.Concat(hosts.Where(h => Names.IsDbHost(h) || h == "%").Select(h => $"DROP USER IF EXISTS {Account(user, h)};\n")), ct);
    }

    public async Task<long> GetDatabaseSizeBytesAsync(string name, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(name), "database name");
        var res = await Sql($"SELECT COALESCE(SUM(data_length + index_length), 0) FROM information_schema.tables WHERE table_schema = '{name}';", ct);
        return long.TryParse(res.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
