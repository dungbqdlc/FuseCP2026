using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace OpenHost.Panel.Agents;

public static class PanelInfo
{
    public static string Version { get; } =
        typeof(PanelInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
}

/// <summary>
/// The agent binaries the panel serves under /downloads. deploy/build-panel.sh builds them together with the
/// panel and writes their version to downloads/VERSION; without that file the panel's own version is used.
/// </summary>
public sealed class AgentBundle(IOptions<PanelOptions> options)
{
    public static readonly string[] FileNames = ["openhost-agent-linux-x64", "openhost-agent-linux-arm64", "openhost-agent-win-x64.exe"];
    private readonly ConcurrentDictionary<string, (long Length, DateTime Mtime, string Sha)> _cache = new();

    public string Directory => Path.Combine(Path.GetFullPath(options.Value.DataDir), "downloads");

    /// <summary>Version and SHA-256 of each agent binary present; null when none are.</summary>
    public (string Version, Dictionary<string, string> Files)? Current()
    {
        var files = new Dictionary<string, string>();
        foreach (var name in FileNames)
        {
            var info = new FileInfo(Path.Combine(Directory, name));
            if (!info.Exists) continue;
            if (!_cache.TryGetValue(name, out var c) || c.Length != info.Length || c.Mtime != info.LastWriteTimeUtc)
            {
                using var s = info.OpenRead();
                c = (info.Length, info.LastWriteTimeUtc, Convert.ToHexString(SHA256.HashData(s)));
                _cache[name] = c;
            }
            files[name] = c.Sha;
        }
        if (files.Count == 0) return null;
        var versionFile = Path.Combine(Directory, "VERSION");
        var version = File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : PanelInfo.Version;
        return (version, files);
    }

    public string? Version => Current()?.Version;
}
