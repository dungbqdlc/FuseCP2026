using System.Text.RegularExpressions;

namespace OpenHost.Panel.Api;

public static partial class Validation
{
    [GeneratedRegex("^[a-z][a-z0-9_.-]{2,31}$")]
    private static partial Regex UsernameRegex();

    [GeneratedRegex("^[a-z]+(\\.[a-z0-9_]+)+$")]
    private static partial Regex JobTypeRegex();

    public static bool IsValidUsername(string? s) => s is not null && UsernameRegex().IsMatch(s);
    public static bool IsValidJobType(string? s) => s is not null && s.Length <= 64 && JobTypeRegex().IsMatch(s);
    public static bool IsStrongEnough(string? password) => password is { Length: >= 10 };

    public static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
