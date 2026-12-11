using System.Text.RegularExpressions;

namespace OpenHost.Providers.Linux;

/// <summary>
/// Reads and sets simple directives ("name value;") directly inside the main, events or http block of
/// nginx.conf. Works line by line and keeps everything else untouched; nested blocks are skipped.
/// </summary>
public static partial class NginxConf
{
    public const string Main = "main", Events = "events", Http = "http";

    /// <summary>The value of the active directive, or null if it is not set (nginx default applies).</summary>
    public static string? Get(string text, string block, string name)
    {
        var lines = Split(text);
        foreach (var i in DirectLines(lines, block))
        {
            var m = DirectiveRe().Match(lines[i]);
            if (m.Success && !m.Groups["c"].Success && m.Groups["n"].Value == name) return m.Groups["v"].Value.Trim();
        }
        return null;
    }

    /// <summary>Sets (or with an empty value removes) the directive. Throws if the block does not exist.</summary>
    public static string Set(string text, string block, string name, string value)
    {
        var lines = Split(text);
        var direct = DirectLines(lines, block).ToList();
        if (block != Main && Opening(lines, block) < 0) throw new InvalidOperationException($"nginx.conf has no {block} block.");
        int? active = null, commented = null;
        foreach (var i in direct)
        {
            var m = DirectiveRe().Match(lines[i]);
            if (!m.Success || m.Groups["n"].Value != name) continue;
            if (!m.Groups["c"].Success) active ??= i;
            else commented ??= i;
        }
        if (value.Length == 0)
        {
            if (active is { } a) lines.RemoveAt(a);
            return Join(lines);
        }
        if (active is { } at) lines[at] = Indent(lines[at]) + $"{name} {value};";
        else if (commented is { } ct) lines[ct] = Indent(lines[ct]) + $"{name} {value};";
        else if (block == Main)
        {
            // After the leading "user"/"worker_processes"/"pid" lines, before the first block.
            var firstBlock = lines.FindIndex(l => BlockRe().IsMatch(l));
            lines.Insert(firstBlock < 0 ? lines.Count : firstBlock, $"{name} {value};");
        }
        else
        {
            var open = Opening(lines, block);
            var sample = direct.FirstOrDefault(i => lines[i].Trim().Length > 0, -1);
            var indent = sample >= 0 && Indent(lines[sample]).Length > 0 ? Indent(lines[sample]) : "\t";
            lines.Insert(open + 1, indent + $"{name} {value};");
        }
        return Join(lines);
    }

    private static List<string> Split(string text) => text.Replace("\r\n", "\n").Split('\n').ToList();
    private static string Join(List<string> lines) => string.Join('\n', lines);
    private static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];

    private static int Opening(List<string> lines, string block) =>
        lines.FindIndex(l => Regex.IsMatch(StripComment(l), $@"^\s*{block}\s*\{{"));

    /// <summary>Indexes of lines at depth 1 inside the block (depth 0 for main), comments included.</summary>
    private static IEnumerable<int> DirectLines(List<string> lines, string block)
    {
        int start, depthWanted;
        if (block == Main) { start = 0; depthWanted = 0; }
        else
        {
            var open = Opening(lines, block);
            if (open < 0) yield break;
            start = open + 1; depthWanted = 0;
        }
        var depth = 0;
        for (var i = start; i < lines.Count; i++)
        {
            var code = StripComment(lines[i]);
            var opens = code.Count(c => c == '{');
            var closes = code.Count(c => c == '}');
            if (depth == depthWanted && opens == 0 && closes == 0) yield return i;
            depth += opens - closes;
            if (depth < 0) yield break; // end of the block we were in
        }
    }

    private static string StripComment(string line)
    {
        var i = line.IndexOf('#');
        return i < 0 ? line : line[..i];
    }

    // "name value;" or "# name value;"
    [GeneratedRegex(@"^\s*(?<c>#\s*)?(?<n>[a-z_]+)\s+(?<v>[^;#{}]+);")]
    private static partial Regex DirectiveRe();
    [GeneratedRegex(@"^\s*[a-z_]+\s*\{")]
    private static partial Regex BlockRe();
}
