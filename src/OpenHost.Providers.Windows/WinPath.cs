namespace OpenHost.Providers.Windows;

/// <summary>Backslash path helpers: Windows paths must stay Windows paths even when tests run on Linux.</summary>
internal static class WinPath
{
    public static string Combine(params string[] parts) =>
        string.Join('\\', parts.Where(p => p.Length > 0).Select((p, i) => i == 0 ? p.TrimEnd('\\', '/') : p.Trim('\\', '/').Replace('/', '\\')));

    public static string? Directory(string path)
    {
        var p = path.TrimEnd('\\');
        var i = p.LastIndexOf('\\');
        return i <= 0 ? null : p[..i];
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or below it (no ".." tricks).</summary>
    public static bool IsInside(string path, string root) =>
        !path.Split('\\', '/').Contains("..") &&
        (path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
}
