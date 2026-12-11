using System.Text.RegularExpressions;

namespace OpenHost.Providers;

/// <summary>Kinds of setting values. Every value is validated against its kind before it reaches a config file.</summary>
public static class SettingKinds
{
    /// <summary>Whole number between Min and Max.</summary>
    public const string Int = "int";
    /// <summary>Size such as 512, 64M, 2G (K/M/G suffix).</summary>
    public const string Size = "size";
    /// <summary>"on" or "off".</summary>
    public const string Bool = "bool";
    /// <summary>One of Options.</summary>
    public const string Enum = "enum";
    /// <summary>Short token: letters, digits and . _ / : + - (time zones, IP addresses).</summary>
    public const string Text = "text";
    /// <summary>"auto" or a whole number.</summary>
    public const string AutoInt = "autoInt";
    /// <summary>"30000-30100": low and high port, both 1024 or more.</summary>
    public const string PortRange = "portRange";
}

/// <summary>A setting a configurator can change. An empty value means "back to the default".</summary>
public sealed record SettingDef(string Key, string Label, string Kind, string? Default = null, string? Hint = null,
    long Min = 0, long Max = int.MaxValue, string[]? Options = null, bool Restart = false);

public sealed record ConfigSetting(string Key, string Label, string Kind, string? Value, string? Default, string? Hint,
    long Min, long Max, string[]? Options, bool Restart);

/// <summary>One service's settings as read from the server.</summary>
/// <param name="Id">Prefix of the setting keys, e.g. "nginx" or "php-8.3".</param>
/// <param name="ApplyNote">What happens on save, e.g. "nginx -t, then reload".</param>
public sealed record ConfigGroup(string Id, string Title, string Service, ConfigSetting[] Settings, string? ApplyNote = null, string? Error = null);

/// <summary>Reads and changes the server-wide settings of one service (not per website).</summary>
public interface IServiceConfigurator
{
    string Id { get; }
    string Title { get; }
    IReadOnlyList<SettingDef> Definitions { get; }
    Task<ConfigGroup> ReadAsync(CancellationToken ct);
    /// <summary>Values are already validated and keyed without the group prefix. Returns what was done.</summary>
    Task<string> ApplyAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct);
}

public static partial class ConfigValues
{
    public static ConfigSetting With(this SettingDef d, string? value) =>
        new(d.Key, d.Label, d.Kind, value, d.Default, d.Hint, d.Min, d.Max, d.Options, d.Restart);

    /// <summary>Throws ArgumentException unless value fits the setting. Returns the normalized value ("" = default).</summary>
    public static string Validate(SettingDef d, string? value)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) return "";
        bool ok;
        switch (d.Kind)
        {
            case SettingKinds.Int:
                ok = IntRe().IsMatch(v) && long.Parse(v) >= d.Min && long.Parse(v) <= d.Max;
                break;
            case SettingKinds.Size:
                v = v.ToUpperInvariant();
                ok = SizeRe().IsMatch(v) && ToBytes(v) is var b && b >= d.Min && b <= (d.Max == int.MaxValue ? long.MaxValue : d.Max);
                break;
            case SettingKinds.Bool:
                v = v.ToLowerInvariant() switch { "on" or "true" or "1" or "yes" => "on", "off" or "false" or "0" or "no" => "off", _ => v };
                ok = v is "on" or "off";
                break;
            case SettingKinds.Enum:
                ok = d.Options?.Contains(v) == true;
                break;
            case SettingKinds.Text:
                ok = TextRe().IsMatch(v);
                break;
            case SettingKinds.AutoInt:
                v = v.ToLowerInvariant();
                ok = v == "auto" || (IntRe().IsMatch(v) && long.Parse(v) >= Math.Max(1, d.Min) && long.Parse(v) <= d.Max);
                break;
            case SettingKinds.PortRange:
                var m = PortRangeRe().Match(v);
                ok = m.Success && int.Parse(m.Groups[1].Value) is var lo && int.Parse(m.Groups[2].Value) is var hi && lo >= 1024 && hi <= 65535 && lo < hi;
                if (ok) v = $"{m.Groups[1].Value}-{m.Groups[2].Value}";
                break;
            default:
                ok = false;
                break;
        }
        if (!ok) throw new ArgumentException($"Invalid value for {d.Label} ({d.Key}): '{value}'.");
        return v;
    }

    /// <summary>"64M" → 67108864. Plain numbers are bytes.</summary>
    public static long ToBytes(string size)
    {
        var s = size.Trim().ToUpperInvariant();
        var mult = s[^1] switch { 'K' => 1024L, 'M' => 1024L * 1024, 'G' => 1024L * 1024 * 1024, _ => 1L };
        return long.Parse(mult == 1 ? s : s[..^1]) * mult;
    }

    /// <summary>67108864 → "64M"; keeps exact values, so 1000 stays "1000".</summary>
    public static string FromBytes(long bytes)
    {
        if (bytes > 0 && bytes % (1024L * 1024 * 1024) == 0) return $"{bytes / (1024L * 1024 * 1024)}G";
        if (bytes > 0 && bytes % (1024L * 1024) == 0) return $"{bytes / (1024L * 1024)}M";
        if (bytes > 0 && bytes % 1024 == 0) return $"{bytes / 1024}K";
        return bytes.ToString();
    }

    [GeneratedRegex(@"^\d{1,12}$")] private static partial Regex IntRe();
    [GeneratedRegex(@"^\d{1,9}[KMG]?$")] private static partial Regex SizeRe();
    [GeneratedRegex(@"^[A-Za-z0-9_./:+-]{1,64}$")] private static partial Regex TextRe();
    [GeneratedRegex(@"^(\d{4,5})\s*[- ]\s*(\d{4,5})$")] private static partial Regex PortRangeRe();
}

/// <summary>
/// Minimal editor for php.ini-style files (key = value, ';' comments). Keeps every other line as it is,
/// so admin edits and comments survive. Section headers are ignored: PHP applies the main keys wherever they are.
/// </summary>
public static partial class IniFile
{
    /// <summary>The value of the last active (uncommented) line for the key, or null.</summary>
    public static string? Get(string text, string key)
    {
        string? found = null;
        foreach (var line in Lines(text))
        {
            var m = LineRe().Match(line);
            if (m.Success && !m.Groups["c"].Success && m.Groups["k"].Value.Equals(key, StringComparison.OrdinalIgnoreCase))
                found = Unquote(m.Groups["v"].Value.Trim());
        }
        return found;
    }

    /// <summary>Sets the key (replacing active lines, else un-commenting the first commented one, else appending). Empty value comments it out.</summary>
    public static string Set(string text, string key, string value)
    {
        var lines = Lines(text).ToList();
        var done = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var m = LineRe().Match(lines[i]);
            if (!m.Success || !m.Groups["k"].Value.Equals(key, StringComparison.OrdinalIgnoreCase) || m.Groups["c"].Success) continue;
            if (value.Length == 0) lines[i] = ";" + lines[i];
            else if (!done) { lines[i] = $"{m.Groups["k"].Value} = {value}"; done = true; }
            else lines[i] = ";" + lines[i]; // a second active line would win over ours: comment it
        }
        if (value.Length > 0 && !done)
        {
            var idx = lines.FindIndex(l => LineRe().Match(l) is { Success: true } m && m.Groups["c"].Success && m.Groups["k"].Value.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) lines[idx] = $"{key} = {value}";
            else
            {
                if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
                lines.Add($"{key} = {value}");
                lines.Add("");
            }
        }
        return string.Join('\n', lines);
    }

    private static IEnumerable<string> Lines(string text) => text.Replace("\r\n", "\n").Split('\n');
    private static string Unquote(string v) => v.Length >= 2 && v[0] == '"' && v[^1] == '"' ? v[1..^1] : v;

    // "key = value", optionally commented with ';' (php.ini) or '#'.
    [GeneratedRegex(@"^\s*(?<c>[;#]\s*)?(?<k>[A-Za-z0-9_.\-]+)\s*=\s*(?<v>[^;\r\n]*)")]
    private static partial Regex LineRe();
}
