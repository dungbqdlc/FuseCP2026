using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenHost.Panel.Agents;
using OpenHost.Panel.Data;
using OpenHost.Panel.Security;

namespace OpenHost.Panel.Api;

public static class ServerEndpoints
{
    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static void MapServers(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/servers").RequireAuthorization(Policies.Admin);

        g.MapGet("/", async (PanelDbContext db, AgentBundle bundle) =>
        {
            var latest = bundle.Version;
            return (await db.Servers.AsNoTracking().OrderBy(s => s.Name).ToListAsync()).Select(s => ServerDto.From(s, latest));
        });

        g.MapGet("/{id:guid}", async (Guid id, PanelDbContext db, AgentBundle bundle) =>
            await db.Servers.FindAsync(id) is { } s ? Results.Ok(ServerDto.From(s, bundle.Version)) : Results.NotFound());

        // Panel version and the agent version it serves (for "update available" hints).
        app.MapGet("/api/system/version", (AgentBundle bundle) => new { panel = PanelInfo.Version, agent = bundle.Version })
            .RequireAuthorization(Policies.Admin);

        // Self-update of one agent to the binaries this panel serves.
        g.MapPost("/{id:guid}/agent-update", async (Guid id, ClaimsPrincipal p, PanelDbContext db, JobService jobs, AgentBundle bundle, Audit audit) =>
        {
            var server = await db.Servers.FindAsync(id);
            if (server is null) return Results.NotFound();
            if (bundle.Current() is not { } current) return Validation.Problem("agent", "The panel has no agent binaries in its downloads folder.");
            if (!(server.Capabilities ?? "").Split(',').Contains(Contracts.JobTypes.AgentUpdate))
                return Validation.Problem("agent", "This agent is too old to update itself: run the install command on the server once.");
            if (!Contracts.AgentVersions.IsOlder(server.AgentVersion, current.Version))
                return Validation.Problem("agent", $"The agent already runs {server.AgentVersion}.");
            var payload = Contracts.Payloads.PayloadJson.Serialize(new Contracts.Payloads.AgentUpdate(current.Version, current.Files));
            var job = await jobs.EnqueueAsync(id, Contracts.JobTypes.AgentUpdate, payload, p.Id());
            await audit.WriteAsync(p.Id(), "agent.update", $"{server.Name}: {server.AgentVersion} -> {current.Version}", job.Id.ToString());
            return Results.Accepted($"/api/jobs/{job.Id}", JobDto.From(job));
        });

        g.MapPost("/", async (CreateServerRequest req, ClaimsPrincipal p, PanelDbContext db, Audit audit) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 128) return Validation.Problem("name", "1-128 characters.");
            var server = new Server { Name = req.Name.Trim() };
            db.Servers.Add(server);
            await db.SaveChangesAsync();
            await audit.WriteAsync(p.Id(), "server.create", server.Name);
            return Results.Created($"/api/servers/{server.Id}", ServerDto.From(server));
        });

        // Issues a one-time token. Calling it again invalidates the previous token and,
        // once used, replaces the server's certificate: this is also how an agent is re-installed.
        g.MapPost("/{id:guid}/enrollment-token", async (Guid id, ClaimsPrincipal p, PanelDbContext db, IOptions<PanelOptions> opt, Audit audit) =>
        {
            var server = await db.Servers.FindAsync(id);
            if (server is null) return Results.NotFound();
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            server.EnrollmentTokenHash = HashToken(token);
            server.EnrollmentTokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(opt.Value.EnrollmentTokenMinutes);
            await db.SaveChangesAsync();
            await audit.WriteAsync(p.Id(), "server.enrollment_token", server.Name);
            var url = opt.Value.PublicUrl.TrimEnd('/');
            return Results.Ok(new EnrollmentTokenResponse(token, server.EnrollmentTokenExpiresAt.Value,
                $"curl -fsSL {url}/install/agent.sh | sudo bash -s -- --panel {url} --token {token}",
                $"& ([scriptblock]::Create((iwr -useb {url}/install/agent.ps1))) -Panel {url} -Token {token}"));
        });

        g.MapPost("/{id:guid}/jobs", async (Guid id, CreateJobRequest req, ClaimsPrincipal p, PanelDbContext db, JobService jobs, Audit audit) =>
        {
            if (!await db.Servers.AnyAsync(s => s.Id == id)) return Results.NotFound();
            if (!Validation.IsValidJobType(req.Type)) return Validation.Problem("type", "Expected a dotted job type such as 'system.info'.");
            var job = await jobs.EnqueueAsync(id, req.Type, req.Payload?.GetRawText() ?? "{}", p.Id());
            await audit.WriteAsync(p.Id(), "job.create", job.Type, job.Id.ToString());
            return Results.Accepted($"/api/jobs/{job.Id}", JobDto.From(job));
        });

        g.MapGet("/{id:guid}/jobs", async (Guid id, PanelDbContext db) =>
            (await db.Jobs.AsNoTracking().Where(j => j.ServerId == id).OrderByDescending(j => j.CreatedAt).Take(50).ToListAsync())
                .Select(JobDto.From));

        app.MapGet("/api/jobs", async (PanelDbContext db, int? take) =>
            (await db.Jobs.AsNoTracking().OrderByDescending(j => j.CreatedAt).Take(Math.Clamp(take ?? 20, 1, 200)).ToListAsync())
                .Select(JobDto.From))
            .RequireAuthorization(Policies.Admin);

        app.MapGet("/api/jobs/{id:guid}", async (Guid id, PanelDbContext db) =>
            await db.Jobs.FindAsync(id) is { } j ? Results.Ok(JobDto.From(j)) : Results.NotFound())
            .RequireAuthorization(Policies.Admin);

        // Called by the installer on the managed server. The token is the only credential.
        app.MapPost("/api/agent/enroll", async (EnrollRequest req, PanelDbContext db, CertificateAuthority ca, Audit audit) =>
        {
            if (string.IsNullOrEmpty(req.Token) || string.IsNullOrEmpty(req.CsrPem)) return Results.BadRequest();
            var hash = HashToken(req.Token);
            var server = await db.Servers.FirstOrDefaultAsync(s => s.EnrollmentTokenHash == hash);
            if (server is null || server.EnrollmentTokenExpiresAt < DateTimeOffset.UtcNow) return Results.Unauthorized();

            System.Security.Cryptography.X509Certificates.X509Certificate2 cert;
            try { cert = ca.SignAgentCsr(req.CsrPem, server.Id); }
            catch (CryptographicException) { return Validation.Problem("csrPem", "Invalid certificate signing request."); }

            server.CertificateThumbprint = CertificateAuthority.Thumbprint(cert);
            server.EnrollmentTokenHash = null; // one-time
            server.EnrollmentTokenExpiresAt = null;
            server.Status = ServerStatus.Offline;
            await db.SaveChangesAsync();
            await audit.WriteAsync(null, "server.enrolled", server.Name);
            return Results.Ok(new EnrollResponse(server.Id, cert.ExportCertificatePem(), ca.CaCertificatePem));
        }).AllowAnonymous().RequireRateLimiting("login");

    }
}
