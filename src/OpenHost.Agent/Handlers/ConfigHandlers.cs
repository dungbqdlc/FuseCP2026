using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Hosting.WindowsServices;
using OpenHost.Contracts;
using OpenHost.Contracts.Payloads;
using OpenHost.Providers;

namespace OpenHost.Agent.Handlers;

/// <summary>The services this agent can configure, plus where its providers.json lives.</summary>
public sealed class ServerConfig(IReadOnlyList<IServiceConfigurator> configurators, string dataDir)
{
    public IReadOnlyList<IServiceConfigurator> Configurators => configurators;
    public string ProvidersPath => Path.Combine(dataDir, ProviderRegistration.FileName);

    /// <summary>Finds the group for "php-8.3.memory_limit" (group ids may contain dots, so match the longest prefix).</summary>
    public (IServiceConfigurator Group, SettingDef Def)? Resolve(string fullKey)
    {
        foreach (var c in configurators.OrderByDescending(c => c.Id.Length))
        {
            if (!fullKey.StartsWith(c.Id + ".", StringComparison.Ordinal)) continue;
            var key = fullKey[(c.Id.Length + 1)..];
            var def = c.Definitions.FirstOrDefault(d => d.Key == key);
            return def is null ? null : (c, def);
        }
        return null;
    }
}

public sealed class ConfigGetHandler(ServerConfig config) : IJobHandler
{
    public string JobType => JobTypes.SystemConfigGet;

    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var groups = new List<ConfigGroup>();
        foreach (var c in config.Configurators)
        {
            try { groups.Add(await c.ReadAsync(ct)); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One broken service must not hide the others.
                groups.Add(new ConfigGroup(c.Id, c.Title, c.Id, c.Definitions.Select(d => d.With(null)).ToArray(), null, e.Message));
            }
        }
        var providers = FileUtil.ReadOrNull(config.ProvidersPath) ?? "{}";
        return JobOutcome.Ok(new { os = AgentInfo.Os, providersPath = config.ProvidersPath, providers, groups });
    }
}

public sealed class ConfigSetHandler(ServerConfig config, Func<string?> restartAgent) : IJobHandler
{
    public string JobType => JobTypes.SystemConfigSet;

    public async Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        var p = PayloadJson.Deserialize<ServerConfigSet>(payload);
        // Validate everything before touching anything.
        var byGroup = new Dictionary<IServiceConfigurator, Dictionary<string, string>>();
        foreach (var (fullKey, value) in p.Values ?? [])
        {
            if (config.Resolve(fullKey) is not { } r) return JobOutcome.Fail($"Unknown setting '{fullKey}' on this server.");
            string normalized;
            try { normalized = ConfigValues.Validate(r.Def, value); }
            catch (ArgumentException e) { return JobOutcome.Fail(e.Message); }
            if (!byGroup.TryGetValue(r.Group, out var values)) byGroup[r.Group] = values = new();
            values[r.Def.Key] = normalized;
        }
        if (p.Providers is not null)
        {
            try { ProviderRegistration.Validate(p.Providers, FileUtil.ReadOrNull(config.ProvidersPath) ?? "{}"); }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
            { return JobOutcome.Fail("providers.json is not valid: " + e.Message); }
        }

        var applied = new List<string>();
        foreach (var c in config.Configurators.Where(byGroup.ContainsKey))
            applied.Add(await c.ApplyAsync(byGroup[c], ct));

        string? restart = null;
        var saved = false;
        if (p.Providers is not null && p.Providers != FileUtil.ReadOrNull(config.ProvidersPath))
        {
            if (File.Exists(config.ProvidersPath)) File.Copy(config.ProvidersPath, $"{config.ProvidersPath}.bak.{DateTime.Now:yyyyMMddHHmmss}", true);
            await FileUtil.WriteAtomicAsync(config.ProvidersPath, p.Providers, ct);
            saved = true;
            restart = restartAgent();
            applied.Add(restart is null
                ? "providers.json: đã lưu; khởi động lại agent để áp dụng."
                : "providers.json: đã lưu; agent tự khởi động lại sau vài giây.");
        }
        return JobOutcome.Ok(new { applied, providersSaved = saved, agentRestart = restart });
    }
}

/// <summary>Restarts the agent a few seconds from now, after the job result has reached the panel.</summary>
public static class AgentRestarter
{
    /// <returns>How it will restart ("systemd" / "service"), or null when the agent runs in a console.</returns>
    public static string? Schedule()
    {
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("INVOCATION_ID") is not null)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                try { Process.Start(new ProcessStartInfo("systemctl", ["restart", "--no-block", "openhost-agent.service"]) { UseShellExecute = false }); }
                catch { Environment.Exit(75); } // Restart=always brings it back
            });
            return "systemd";
        }
        if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
        {
            // A child process survives the service stop and starts it again.
            Process.Start(new ProcessStartInfo("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep 3; Restart-Service OpenHostAgent -Force"])
            { UseShellExecute = false, CreateNoWindow = true });
            return "service";
        }
        return null;
    }
}
