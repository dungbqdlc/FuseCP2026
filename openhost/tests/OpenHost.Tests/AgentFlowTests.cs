using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenHost.Agent;
using OpenHost.Agent.Handlers;
using OpenHost.Contracts;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;
using OpenHost.Providers;

namespace OpenHost.Tests;

public class AgentFlowTests : IClassFixture<PanelFactory>
{
    private readonly PanelFactory _f;
    public AgentFlowTests(PanelFactory f) => _f = f;

    private async Task<(ServerDto Server, string Token)> NewServerWithTokenAsync(HttpClient admin, string name)
    {
        var server = (await (await admin.PostAsJsonAsync("/api/servers", new CreateServerRequest(name), Json.Options))
            .Content.ReadFromJsonAsync<ServerDto>(Json.Options))!;
        var token = (await (await admin.PostAsync($"/api/servers/{server.Id}/enrollment-token", null))
            .Content.ReadFromJsonAsync<EnrollmentTokenResponse>(Json.Options))!;
        Assert.Contains(token.Token, token.LinuxInstallCommand);
        return (server, token.Token);
    }

    [Fact]
    public async Task Agent_enrolls_connects_and_runs_a_job()
    {
        var admin = await _f.LoginAsync();
        var (server, token) = await NewServerWithTokenAsync(admin, "web-01");
        var dataDir = Path.Combine(Path.GetTempPath(), "openhost-agent-" + Guid.NewGuid().ToString("N"));

        // 1. Enrollment trades the token for a certificate, once.
        var state = await Enrollment.EnrollAsync("http://localhost", token, dataDir, false, _f.Server.CreateHandler());
        Assert.Equal(server.Id, state.ServerId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Enrollment.EnrollAsync("http://localhost", token, dataDir + "-again", false, _f.Server.CreateHandler()));

        // 2. The agent connects with its certificate and says hello.
        using var cert = AgentState.LoadClientCertificate(dataDir);
        var connection = new AgentConnection([new PingHandler(), new SystemInfoHandler()], NullLogger<AgentConnection>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = connection.RunAsync("http://localhost", new ClientCertHandler(cert, _f.Server.CreateHandler()), cts.Token);

        var online = await WaitForAsync(async () =>
        {
            var s = await admin.GetFromJsonAsync<ServerDto>($"/api/servers/{server.Id}", Json.Options);
            return s!.Status == ServerStatus.Online ? s : null;
        });
        Assert.Equal(AgentInfo.Os, online.Os);
        Assert.Contains(JobTypes.SystemInfo, online.Capabilities);

        // 3. A queued job reaches the agent and its result comes back.
        var job = (await (await admin.PostAsJsonAsync($"/api/servers/{server.Id}/jobs",
            new CreateJobRequest(JobTypes.SystemInfo, null), Json.Options)).Content.ReadFromJsonAsync<JobDto>(Json.Options))!;
        var done = await WaitForAsync(async () =>
        {
            var j = await admin.GetFromJsonAsync<JobDto>($"/api/jobs/{job.Id}", Json.Options);
            return j!.Status is JobStatus.Succeeded or JobStatus.Failed ? j : null;
        });
        Assert.Equal(JobStatus.Succeeded, done.Status);
        using var result = JsonDocument.Parse(done.ResultJson!);
        Assert.Equal(Environment.MachineName, result.RootElement.GetProperty("hostname").GetString());

        // 4. Unknown job types fail cleanly instead of hanging.
        var unknown = (await (await admin.PostAsJsonAsync($"/api/servers/{server.Id}/jobs",
            new CreateJobRequest("web.site.create", JsonDocument.Parse("{}").RootElement), Json.Options)).Content.ReadFromJsonAsync<JobDto>(Json.Options))!;
        var failed = await WaitForAsync(async () =>
        {
            var j = await admin.GetFromJsonAsync<JobDto>($"/api/jobs/{unknown.Id}", Json.Options);
            return j!.Status == JobStatus.Failed ? j : null;
        });
        Assert.Contains("cannot run", failed.Error);

        cts.Cancel();
        try { await run; } catch (Exception e) when (e is OperationCanceledException or RpcException) { }
        Directory.Delete(dataDir, true);
    }

    [Fact]
    public async Task Gateway_rejects_certificates_not_issued_by_the_panel()
    {
        using var key = ECDsa.Create();
        var req = new CertificateRequest("CN=imposter", key, HashAlgorithmName.SHA256);
        using var selfSigned = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var connection = new AgentConnection([new PingHandler()], NullLogger<AgentConnection>.Instance);

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            connection.RunAsync("http://localhost", new ClientCertHandler(selfSigned, _f.Server.CreateHandler()), CancellationToken.None));
        // The gateway ends the call with Unauthenticated; on a bidi stream the client may instead see the
        // call torn down (Cancelled) if it was still writing its hello when the server finished. Both mean rejected.
        Assert.Contains(ex.StatusCode, new[] { StatusCode.Unauthenticated, StatusCode.Cancelled });
    }

    [Fact]
    public async Task Enrollment_requires_a_valid_token()
    {
        var resp = await _f.CreateClient().PostAsJsonAsync("/api/agent/enroll", new EnrollRequest("not-a-token", "x"));
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> probe) where T : class
    {
        for (var i = 0; i < 100; i++)
        {
            if (await probe() is { } value) return value;
            await Task.Delay(100);
        }
        throw new TimeoutException("Condition not met within 10 seconds.");
    }
}
