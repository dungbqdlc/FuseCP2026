using System.Globalization;
using OpenHost.Contracts;

namespace OpenHost.Providers.Windows;

/// <summary>
/// SQL Server through sqlcmd with Windows authentication (the agent's service account must be sysadmin).
/// T-SQL goes over stdin. Names and passwords are validated against strict patterns first (no quotes,
/// brackets or backslashes), which is what makes the [ident] and N'...' quoting below safe.
/// Each customer gets a SQL login that is db_owner of its own databases only.
/// </summary>
public sealed class MsSqlServer(MsSqlSettings settings, ICommandRunner run) : IDatabaseServer
{
    public string Engine => "mssql";

    private Task<CommandResult> Sql(string sql, CancellationToken ct) =>
        // -b: exit code 1 on error; -h -1 -W: bare values for scalar queries; -E: Windows auth.
        run.RunCheckedAsync(settings.Sqlcmd, ["-S", settings.Server, "-E", "-b", "-h", "-1", "-W"], "SET NOCOUNT ON;\n" + sql + "\nGO\n", ct);

    public Task CreateDatabaseAsync(string name, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(name), "database name");
        return Sql($"IF DB_ID(N'{name}') IS NULL CREATE DATABASE [{name}];", ct);
    }

    public Task DeleteDatabaseAsync(string name, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(name), "database name");
        // Drop open connections first, or DROP DATABASE fails while the website is using it.
        return Sql($"IF DB_ID(N'{name}') IS NOT NULL\nBEGIN\n  ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;\n  DROP DATABASE [{name}];\nEND", ct);
    }

    /// <remarks>SQL Server logins are not host-bound; <paramref name="hosts"/> is ignored (use the firewall for that).</remarks>
    public Task CreateOrUpdateUserAsync(string user, string password, IReadOnlyList<string> databases, IReadOnlyList<string> hosts, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(user), "database user");
        Names.Require(Names.IsAcceptablePassword(password), "password");
        Names.Require(databases.All(Names.IsDbName), "database name");
        var sql = $"IF SUSER_ID(N'{user}') IS NULL BEGIN CREATE LOGIN [{user}] WITH PASSWORD = N'{password}', CHECK_EXPIRATION = OFF END\n" +
                  $"ELSE BEGIN ALTER LOGIN [{user}] WITH PASSWORD = N'{password}' END;\n" +
                  string.Concat(databases.Select(d =>
                      $"EXEC(N'USE [{d}]; IF USER_ID(N''{user}'') IS NULL CREATE USER [{user}] FOR LOGIN [{user}]; ALTER ROLE db_owner ADD MEMBER [{user}];');\n"));
        return Sql(sql, ct);
    }

    public Task DeleteUserAsync(string user, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(user), "database user");
        return Sql($"IF SUSER_ID(N'{user}') IS NOT NULL DROP LOGIN [{user}];", ct);
    }

    public async Task<long> GetDatabaseSizeBytesAsync(string name, CancellationToken ct)
    {
        Names.Require(Names.IsDbName(name), "database name");
        var res = await Sql($"SELECT COALESCE(SUM(CAST(size AS bigint)), 0) * 8192 FROM sys.master_files WHERE database_id = DB_ID(N'{name}');", ct);
        return long.TryParse(res.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
