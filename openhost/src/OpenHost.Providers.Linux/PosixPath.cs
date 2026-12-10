namespace OpenHost.Providers.Linux;

/// <summary>
/// '/'-separated path helpers. System.IO.Path follows the host OS, so on Windows (CI, tooling) it would
/// produce backslashes; Linux configs must always use POSIX paths.
/// </summary>
internal static class PosixPath
{
    public static string Combine(params string[] parts)
    {
        var result = "";
        foreach (var p in parts)
        {
            if (p.Length == 0) continue;
            result = p.StartsWith('/') || result.Length == 0 ? p : result.TrimEnd('/') + "/" + p;
        }
        return result;
    }

    /// <summary>Resolves "." and ".." segments; the path must be absolute.</summary>
    public static string Normalize(string path)
    {
        if (!path.StartsWith('/')) throw new ArgumentException("Path must be absolute.");
        var stack = new List<string>();
        foreach (var seg in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            stack.Add(seg);
        }
        return "/" + string.Join('/', stack);
    }

    public static string? Directory(string path)
    {
        var p = path.TrimEnd('/');
        var i = p.LastIndexOf('/');
        return i < 0 ? null : i == 0 ? "/" : p[..i];
    }
}
