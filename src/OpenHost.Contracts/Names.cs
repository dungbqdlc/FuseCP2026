using System.Text.RegularExpressions;

namespace OpenHost.Contracts;

/// <summary>
/// Validation shared by panel (reject early, explain to the user) and agent (defence in depth:
/// these values end up in file names, config files and command arguments).
/// </summary>
public static partial class Names
{
    [GeneratedRegex(@"^(?=.{1,253}$)(?!-)([a-z0-9-]{1,63}(?<!-)\.)+[a-z]{2,63}$")]
    private static partial Regex DomainRegex();

    [GeneratedRegex("^[a-z][a-z0-9]{2,30}$")]
    private static partial Regex SystemUserRegex();

    [GeneratedRegex("^[a-z0-9]{8,32}$")]
    private static partial Regex SiteIdRegex();

    [GeneratedRegex("^[a-z][a-z0-9_]{2,31}$")]
    private static partial Regex DbNameRegex();

    [GeneratedRegex(@"^\d\.\d$")]
    private static partial Regex PhpVersionRegex();

    [GeneratedRegex("^[a-z][a-z0-9_.-]{2,31}$")]
    private static partial Regex FtpUserRegex();

    [GeneratedRegex(@"^[a-zA-Z0-9._-]+(/[a-zA-Z0-9._-]+)*$")]
    private static partial Regex SubPathRegex();

    public static bool IsDomain(string? s) => s is not null && DomainRegex().IsMatch(s);
    public static bool IsSystemUser(string? s) => s is not null && SystemUserRegex().IsMatch(s);
    public static bool IsSiteId(string? s) => s is not null && SiteIdRegex().IsMatch(s);
    /// <summary>MySQL database and user names (max 32 chars for users in MariaDB/MySQL 8).</summary>
    public static bool IsDbName(string? s) => s is not null && DbNameRegex().IsMatch(s);
    public static bool IsPhpVersion(string? s) => s is not null && PhpVersionRegex().IsMatch(s);
    public static bool IsFtpUser(string? s) => s is not null && FtpUserRegex().IsMatch(s);
    public static bool IsSafeSubPath(string? s) => s is not null && s.Length <= 200 && SubPathRegex().IsMatch(s) && !s.Split('/').Any(p => p is "." or "..");
    /// <summary>Passwords travel over stdin or APIs, never argv, but control characters and quotes are still refused.</summary>
    public static bool IsAcceptablePassword(string? s) =>
        s is { Length: >= 10 and <= 128 } && s.All(c => c >= 0x20 && c < 0x7f && c != '\'' && c != '"' && c != '\\' && c != '`');

    public static void Require(bool ok, string what)
    {
        if (!ok) throw new ArgumentException($"Invalid {what}.");
    }

    /// <summary>MySQL account host: "localhost" or a literal IP address. No wildcards.</summary>
    public static bool IsDbHost(string? s) =>
        s == "localhost" || (s is { Length: > 0 and <= 45 } && System.Net.IPAddress.TryParse(s, out var ip) && ip.ToString() == s);
}
