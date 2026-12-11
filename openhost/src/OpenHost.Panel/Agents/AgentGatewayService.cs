using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenHost.Contracts.Agent;
using OpenHost.Panel.Data;
using OpenHost.Panel.Security;

namespace OpenHost.Panel.Agents;

/// <summary>gRPC endpoint every agent keeps a stream open to. Authenticated by the agent's client certificate.</summary>
public class AgentGatewayService(
    IServiceScopeFactory scopes,
    AgentSessions sessions,
    CertificateAuthority ca,
    IOptions<PanelOptions> options,
    ILogger<AgentGatewayService> log) : AgentGateway.AgentGatewayBase
{
    internal static TimeSpan DispatchPoll = TimeSpan.FromSeconds(5);

    public override async Task Connect(IAsyncStreamReader<AgentMessage> requests, IServerStreamWriter<PanelMessage> responses, ServerCallContext context)
    {
        var cert = context.GetHttpContext().Connection.ClientCertificate;
        var serverId = await AuthenticateAsync(cert, context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "A valid agent certificate is required."));

        if (!await requests.MoveNext(context.CancellationToken) || requests.Current.BodyCase != AgentMessage.BodyOneofCase.Hello)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "First message must be hello."));

        await OnHelloAsync(serverId, requests.Current.Hello, context.CancellationToken);
        await responses.WriteAsync(new PanelMessage
        {
            Welcome = new Welcome { ServerId = serverId.ToString(), HeartbeatSeconds = options.Value.AgentHeartbeatSeconds }
        });

        var session = sessions.Open(serverId);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, session.Closed);
        var ct = linked.Token;
        log.LogInformation("Agent {ServerId} connected", serverId);

        try
        {
            var reading = ReadLoopAsync(serverId, requests, ct);
            var dispatching = DispatchLoopAsync(session, responses, ct);
            await Task.WhenAny(reading, dispatching);
            linked.Cancel();
            await Task.WhenAll(reading.ContinueWith(_ => { }), dispatching.ContinueWith(_ => { }));
        }
        finally
        {
            sessions.Remove(session);
            await OnDisconnectAsync(serverId);
            log.LogInformation("Agent {ServerId} disconnected", serverId);
        }
    }

    private async Task<Guid?> AuthenticateAsync(X509Certificate2? cert, CancellationToken ct)
    {
        if (cert is null || !ca.IsIssuedByUs(cert)) return null;
        var thumb = CertificateAuthority.Thumbprint(cert);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelDbContext>();
        var server = await db.Servers.AsNoTracking()
            .FirstOrDefaultAsync(s => s.CertificateThumbprint == thumb && s.Status != ServerStatus.Disabled, ct);
        return server?.Id;
    }

    private async Task OnHelloAsync(Guid serverId, AgentHello hello, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelDbContext>();
        var s = await db.Servers.FirstAsync(x => x.Id == serverId, ct);
        s.Hostname = hello.Hostname;
        s.Os = hello.Os;
        s.OsDescription = hello.OsDescription;
        s.AgentVersion = hello.AgentVersion;
        s.Capabilities = string.Join(',', hello.Capabilities);
        s.IpAddresses = string.Join(',', hello.IpAddresses);
        s.Status = ServerStatus.Online;
        s.LastSeenAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task ReadLoopAsync(Guid serverId, IAsyncStreamReader<AgentMessage> requests, CancellationToken ct)
    {
        while (await requests.MoveNext(ct))
        {
            var msg = requests.Current;
            using var scope = scopes.CreateScope();
            switch (msg.BodyCase)
            {
                case AgentMessage.BodyOneofCase.Heartbeat:
                    var db = scope.ServiceProvider.GetRequiredService<PanelDbContext>();
                    var s = await db.Servers.FirstAsync(x => x.Id == serverId, ct);
                    var hb = msg.Heartbeat;
                    s.LastSeenAt = DateTimeOffset.UtcNow;
                    s.Status = ServerStatus.Online;
                    s.CpuPercent = hb.CpuPercent;
                    s.MemoryTotalBytes = hb.MemoryTotalBytes;
                    s.MemoryUsedBytes = hb.MemoryUsedBytes;
                    s.DiskTotalBytes = hb.DiskTotalBytes;
                    s.DiskFreeBytes = hb.DiskFreeBytes;
                    await db.SaveChangesAsync(ct);
                    break;

                case AgentMessage.BodyOneofCase.JobResult:
                    var r = msg.JobResult;
                    if (Guid.TryParse(r.JobId, out var jobId))
                        await scope.ServiceProvider.GetRequiredService<JobService>()
                            .CompleteAsync(serverId, jobId, r.Success, r.ResultJson, r.Error, ct);
                    break;
            }
        }
    }

    private async Task DispatchLoopAsync(AgentSession session, IServerStreamWriter<PanelMessage> responses, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            List<Job> jobs;
            JobService service;
            using var scope = scopes.CreateScope();
            service = scope.ServiceProvider.GetRequiredService<JobService>();
            jobs = await service.ClaimPendingAsync(session.ServerId, 16, ct);

            foreach (var job in jobs)
                await responses.WriteAsync(new PanelMessage
                {
                    Job = new JobRequest { JobId = job.Id.ToString(), Type = job.Type, PayloadJson = service.PayloadForAgent(job), Attempt = job.Attempts }
                }, ct);

            if (jobs.Count == 0) await session.WaitAsync(DispatchPoll, ct);
        }
    }

    private async Task OnDisconnectAsync(Guid serverId)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelDbContext>();
        await scope.ServiceProvider.GetRequiredService<JobService>().RequeueInFlightAsync(serverId, CancellationToken.None);
        if (!sessions.IsConnected(serverId))
        {
            var s = await db.Servers.FirstOrDefaultAsync(x => x.Id == serverId);
            if (s is not null && s.Status == ServerStatus.Online)
            {
                s.Status = ServerStatus.Offline;
                await db.SaveChangesAsync();
            }
        }
    }
}
