using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Agents;

public class JobService(PanelDbContext db, AgentSessions sessions, IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector = protection.CreateProtector("OpenHost.JobPayload.v1");

    public async Task<Job> EnqueueAsync(Guid serverId, string type, string payloadJson, Guid? createdBy, CancellationToken ct = default,
        Guid? serviceItemId = null, bool sensitive = false, bool deletesItem = false)
    {
        var job = Create(serverId, type, payloadJson, createdBy, serviceItemId, sensitive, deletesItem);
        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        sessions.Notify(serverId);
        return job;
    }

    /// <summary>Builds a job without saving, so callers can save it in the same transaction as their own changes.</summary>
    public Job Create(Guid serverId, string type, string payloadJson, Guid? createdBy, Guid? serviceItemId = null, bool sensitive = false, bool deletesItem = false) => new()
    {
        ServerId = serverId,
        Type = type,
        PayloadJson = sensitive ? _protector.Protect(payloadJson) : payloadJson,
        Sensitive = sensitive,
        CreatedById = createdBy,
        ServiceItemId = serviceItemId,
        DeletesItem = deletesItem,
    };

    public void Notify(Guid serverId) => sessions.Notify(serverId);

    public string PayloadForAgent(Job job) => job.Sensitive ? _protector.Unprotect(job.PayloadJson) : job.PayloadJson;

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
        Finish(job);
        await UpdateItemAsync(job, ct);
        await db.SaveChangesAsync(ct);
    }

    private static void Finish(Job job)
    {
        if (job.Sensitive) job.PayloadJson = "{}"; // secrets are not kept once the agent has them
    }

    private async Task UpdateItemAsync(Job job, CancellationToken ct)
    {
        if (job.ServiceItemId is not { } itemId) return;
        var item = await db.ServiceItems.FindAsync([itemId], ct);
        if (item is null) return;
        // Only the newest job for an item decides its status; an older job finishing late must not override it.
        var newer = await db.Jobs.AnyAsync(j => j.ServiceItemId == itemId && j.Id != job.Id && j.CreatedAt > job.CreatedAt, ct);
        if (newer) return;

        if (job.Status == JobStatus.Succeeded && job.DeletesItem)
        {
            var children = await db.ServiceItems.Where(i => i.ParentItemId == itemId).ToListAsync(ct);
            db.ServiceItems.RemoveRange(children);
            db.ServiceItems.Remove(item);
            return;
        }
        item.Status = job.Status == JobStatus.Succeeded ? ItemStatus.Active : ItemStatus.Failed;
        item.Error = job.Status == JobStatus.Succeeded ? null : job.Error;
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
                Finish(j);
                await UpdateItemAsync(j, ct);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
