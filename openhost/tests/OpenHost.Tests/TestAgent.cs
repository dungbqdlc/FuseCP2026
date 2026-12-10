using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenHost.Agent;
using OpenHost.Agent.Handlers;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;
using OpenHost.Providers;

namespace OpenHost.Tests;

/// <summary>Records every payload it receives; optionally fails.</summary>
public sealed class RecordingHandler(string type, Func<JsonElement, JobOutcome>? behaviour = null) : IJobHandler
{
    public string JobType => type;
    public ConcurrentQueue<string> Payloads { get; } = new();
    public Task<JobOutcome> HandleAsync(JsonElement payload, CancellationToken ct)
    {
        Payloads.Enqueue(payload.GetRawText());
        return Task.FromResult(behaviour?.Invoke(payload) ?? JobOutcome.Ok());
    }
}

/// <summary>A real agent (enrolled, connected over the gRPC gateway) running in-process against the test panel.</summary>
public sealed class TestAgent : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromMinutes(2));
    private Task? _run;
    private string? _dir;
    public Guid ServerId { get; private set; }

    public static async Task<TestAgent> StartAsync(PanelFactory f, HttpClient admin, string name, IEnumerable<IJobHandler> handlers, IEnumerable<string>? extraCaps = null)
    {
        var agent = new TestAgent();
        var server = (await (await admin.PostAsJsonAsync("/api/servers", new CreateServerRequest(name), Json.Options)).Content.ReadFromJsonAsync<ServerDto>(Json.Options))!;
        var token = (await (await admin.PostAsync($"/api/servers/{server.Id}/enrollment-token", null)).Content.ReadFromJsonAsync<EnrollmentTokenResponse>(Json.Options))!;
        agent._dir = Path.Combine(Path.GetTempPath(), "openhost-agent-" + Guid.NewGuid().ToString("N"));
        await Enrollment.EnrollAsync("http://localhost", token.Token, agent._dir, false, f.Server.CreateHandler());
        var cert = AgentState.LoadClientCertificate(agent._dir);
        var conn = new AgentConnection(handlers.Append(new PingHandler()), NullLogger<AgentConnection>.Instance, extraCaps);
        agent._run = conn.RunAsync("http://localhost", new ClientCertHandler(cert, f.Server.CreateHandler()), agent._cts.Token);
        agent.ServerId = server.Id;
        await Wait.ForAsync(async () => (await admin.GetFromJsonAsync<ServerDto>($"/api/servers/{server.Id}", Json.Options))!.Status == ServerStatus.Online ? "ok" : null);
        return agent;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { if (_run is not null) await _run; } catch (Exception e) when (e is OperationCanceledException or RpcException) { }
        if (_dir is not null) try { Directory.Delete(_dir, true); } catch { }
    }
}

public static class Wait
{
    public static async Task<T> ForAsync<T>(Func<Task<T?>> probe, int seconds = 10) where T : class
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (await probe() is { } value) return value;
            await Task.Delay(100);
        }
        throw new TimeoutException($"Condition not met within {seconds} seconds.");
    }
}
