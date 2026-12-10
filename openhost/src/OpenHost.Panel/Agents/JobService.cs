using Microsoft.EntityFrameworkCore;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Agents;

public class JobService(PanelDbContext db, AgentSessions sessions)
{
    public async Task<Job> EnqueueAsync(Guid serverId, string type, string payloadJson, Guid? createdBy, CancellationToken ct = default)
    {
        var job = new Job { ServerId = serverId, Type = type, PayloadJson = payloadJson, CreatedById = createdBy };
        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        sessions.Notify(serverId);
        return job;
    }

    /// <summary>Claims up to <paramref name="max"/> pending jobs for a server and marks them running.</summary>
    public async Task<List<Job>> ClaimPendingAsync(Guid serverId, int max, CancellationToken ct)
    {
        var jobs = await db.Jobs
            .Where(j => j.ServerId == serverId && j.Status == JobStatus.Pending)
            .OrderBy(j => j.CreatedAt).Take(max).ToListAsync(ct);
        foreach (var j in jobs)
        {
            j.Status = JobStatus.Running;
            j.Attempts++;
            j.StartedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return jobs;
    }

    public async Task CompleteAsync(Guid serverId, Guid jobId, bool success, string? resultJson, string? error, CancellationToken ct)
    {
        // Scope by server so one agent cannot report results for another server's jobs.
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId && j.ServerId == serverId, ct);
        if (job is null || job.Status is JobStatus.Succeeded or JobStatus.Failed) return;
        job.Status = success ? JobStatus.Succeeded : JobStatus.Failed;
        job.ResultJson = string.IsNullOrEmpty(resultJson) ? null : resultJson;
        job.Error = success ? null : error;
        job.FinishedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>After a disconnect, jobs the agent never answered go back to the queue (handlers are idempotent).</summary>
    public async Task RequeueInFlightAsync(Guid serverId, CancellationToken ct)
    {
        var running = await db.Jobs.Where(j => j.ServerId == serverId && j.Status == JobStatus.Running).ToListAsync(ct);
        foreach (var j in running)
        {
            if (j.Attempts < j.MaxAttempts) j.Status = JobStatus.Pending;
            else
            {
                j.Status = JobStatus.Failed;
                j.Error = "Agent disconnected before reporting a result.";
                j.FinishedAt = DateTimeOffset.UtcNow;
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
