using System.Runtime.InteropServices;
using System.Text.Json;
using OpenHost.Contracts;
using OpenHost.Providers;

namespace OpenHost.Agent.Handlers;

public sealed class PingHandler : IJobHandler
{
    public string JobType => JobTypes.SystemPing;
    public Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Ok(new { pong = DateTimeOffset.UtcNow }));
}

public sealed class SystemInfoHandler : IJobHandler
{
    public string JobType => JobTypes.SystemInfo;

    public Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Ok(new
        {
            hostname = Environment.MachineName,
            os = AgentInfo.Os,
            osDescription = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.OSArchitecture.ToString(),
            processorCount = Environment.ProcessorCount,
            dotnet = RuntimeInformation.FrameworkDescription,
            agentVersion = AgentInfo.Version,
            uptimeSeconds = Environment.TickCount64 / 1000,
        }));
}
