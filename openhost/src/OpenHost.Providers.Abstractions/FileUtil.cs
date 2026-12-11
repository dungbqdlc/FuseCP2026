namespace OpenHost.Providers;

public static class FileUtil
{
    /// <summary>Writes atomically (temp file + rename) so a crash never leaves a half-written config.</summary>
    public static async Task WriteAtomicAsync(string path, string content, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        await File.WriteAllTextAsync(tmp, content, ct);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Returns the current content (or null) so callers can roll back after a failed reload.</summary>
    public static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    public static void Restore(string path, string? previous)
    {
        if (previous is null) { if (File.Exists(path)) File.Delete(path); }
        else File.WriteAllText(path, previous);
    }
}
