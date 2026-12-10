using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using OpenHost.Contracts.Agent;
using OpenHost.Providers;

namespace OpenHost.Agent;

/// <summary>One session with the panel: hello, then heartbeats out and jobs in, until the stream ends.</summary>
public sealed class AgentConnection(IEnumerable<IJobHandler> handlers, ILogger<AgentConnection> log, IEnumerable<string>? extraCapabilities = null,
    Action? onWelcome = null)
{
    private readonly Dictionary<string, IJobHandler> _handlers = handlers.ToDictionary(h => h.JobType);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _concurrency = new(4, 4);
    private readonly SystemMetrics _metrics = new();

    public static HttpMessageHandler CreateHandler(AgentState state, X509Certificate2 clientCert)
    {
        var handler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true, PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan };
        handler.SslOptions.ClientCertificates = new X509CertificateCollection { clientCert };
        if (state.AllowUntrustedPanelCertificate)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return handler;
    }

    /// <summary>Runs until the panel closes the stream or <paramref name="ct"/> is cancelled.</summary>
    public async Task RunAsync(string panelUrl, HttpMessageHandler httpHandler, CancellationToken ct)
    {
        using var channel = GrpcChannel.ForAddress(panelUrl, new GrpcChannelOptions { HttpHandler = httpHandler, DisposeHttpClient = false });
        var client = new AgentGateway.AgentGatewayClient(channel);
        using var call = client.Connect(cancellationToken: ct);

        var hello = new AgentHello
        {
            AgentVersion = AgentInfo.Version,
            Hostname = Environment.MachineName,
            Os = AgentInfo.Os,
            OsDescription = RuntimeInformation.OSDescription,
        };
        hello.Capabilities.AddRange(_handlers.Keys.Concat(extraCapabilities ?? []).Order());
        hello.IpAddresses.AddRange(AgentInfo.IpAddresses());
        await WriteAsync(call.RequestStream, new AgentMessage { Hello = hello }, ct);

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? heartbeat = null;
        var running = new List<Task>();
        try
        {
            await foreach (var msg in call.ResponseStream.ReadAllAsync(ct))
            {
                switch (msg.BodyCase)
                {
                    case PanelMessage.BodyOneofCase.Welcome:
                        log.LogInformation("Connected to panel as server {ServerId}", msg.Welcome.ServerId);
                        var period = TimeSpan.FromSeconds(Math.Max(5, msg.Welcome.HeartbeatSeconds));
                        heartbeat = HeartbeatLoopAsync(call.RequestStream, period, sessionCts.Token);
                        try { onWelcome?.Invoke(); } catch (Exception e) { log.LogWarning("After connect: {Error}", e.Message); }
                        break;
                    case PanelMessage.BodyOneofCase.Job:
                        running.RemoveAll(t => t.IsCompleted);
                        running.Add(RunJobAsync(call.RequestStream, msg.Job, sessionCts.Token));
                        break;
                }
            }
        }
        finally
        {
            sessionCts.Cancel();
            try { await Task.WhenAll(running.Append(heartbeat ?? Task.CompletedTask)); } catch (OperationCanceledException) { }
        }
    }

    private async Task HeartbeatLoopAsync(IClientStreamWriter<AgentMessage> writer, TimeSpan period, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(period);
        do
        {
            await WriteAsync(writer, new AgentMessage { Heartbeat = _metrics.Sample() }, ct);
        } while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>Job results are read by the web UI, so use camelCase like the panel API.</summary>
    private static readonly JsonSerializerOptions ResultJson = new(JsonSerializerDefaults.Web);

    internal async Task RunJobAsync(IClientStreamWriter<AgentMessage> writer, JobRequest job, CancellationToken ct)
    {
        await _concurrency.WaitAsync(ct);
        var result = new JobResult { JobId = job.JobId };
        try
        {
            if (!_handlers.TryGetValue(job.Type, out var handler))
            {
                result.Success = false;
                result.Error = $"This agent cannot run job type '{job.Type}'.";
            }
            else
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(job.PayloadJson) ? "{}" : job.PayloadJson);
                var outcome = await handler.HandleAsync(doc.RootElement, ct);
                result.Success = outcome.Success;
                result.Error = outcome.Error ?? "";
                result.ResultJson = outcome.Result is null ? "" : JsonSerializer.Serialize(outcome.Result, ResultJson);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Job {JobId} ({Type}) failed", job.JobId, job.Type);
            result.Success = false;
            result.Error = ex.Message;
        }
        finally
        {
            _concurrency.Release();
        }
        await WriteAsync(writer, new AgentMessage { JobResult = result }, ct);
    }

    private async Task WriteAsync(IClientStreamWriter<AgentMessage> writer, AgentMessage msg, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try { await writer.WriteAsync(msg, ct); }
        finally { _writeLock.Release(); }
    }
}
