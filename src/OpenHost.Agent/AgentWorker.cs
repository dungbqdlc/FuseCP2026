using System.Security.Cryptography.X509Certificates;

namespace OpenHost.Agent;

/// <summary>Keeps a connection to the panel open, reconnecting with capped exponential backoff.</summary>
public sealed class AgentWorker(AgentConnection connection, AgentRunOptions options, ILogger<AgentWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var state = AgentState.Load(options.DataDir)
            ?? throw new InvalidOperationException($"Agent is not enrolled. Run: openhost-agent enroll --panel <url> --token <token> (data dir {options.DataDir})");
        using var cert = AgentState.LoadClientCertificate(options.DataDir);
        var delay = TimeSpan.FromSeconds(1);

        while (!stoppingToken.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try
            {
                using var handler = AgentConnection.CreateHandler(state, cert);
                await connection.RunAsync(state.PanelUrl, handler, stoppingToken);
                log.LogWarning("Panel closed the connection");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                log.LogWarning("Connection to {Panel} failed: {Error}", state.PanelUrl, ex.Message);
            }

            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(1)) delay = TimeSpan.FromSeconds(1);
            await Task.Delay(delay + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000)), stoppingToken);
            delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
        }
    }
}

public sealed record AgentRunOptions(string DataDir);
