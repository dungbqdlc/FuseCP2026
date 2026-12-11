using Microsoft.EntityFrameworkCore;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Security;

/// <summary>Reseller-tree authorization: a user manages themselves and every user below them.</summary>
public class AccessControl(PanelDbContext db)
{
    public async Task<bool> CanAccessUserAsync(Guid actorId, UserRole actorRole, Guid targetUserId, CancellationToken ct = default)
    {
        if (actorRole == UserRole.Admin || actorId == targetUserId) return true;

        Guid? current = targetUserId;
        // Walk up from the target; the depth cap guards against a corrupted (cyclic) tree.
        for (var depth = 0; current is not null && depth < 32; depth++)
        {
            var parent = await db.Users.Where(u => u.Id == current).Select(u => u.ParentId).FirstOrDefaultAsync(ct);
            if (parent == actorId) return true;
            current = parent;
        }
        return false;
    }

    /// <summary>Ids of the actor and everyone below them. Admins get null, meaning "everyone".</summary>
    public async Task<HashSet<Guid>?> SubtreeAsync(Guid actorId, UserRole actorRole, CancellationToken ct = default)
    {
        if (actorRole == UserRole.Admin) return null;
        var all = await db.Users.Select(u => new { u.Id, u.ParentId }).ToListAsync(ct);
        var children = all.Where(u => u.ParentId is not null).ToLookup(u => u.ParentId!.Value, u => u.Id);
        var result = new HashSet<Guid> { actorId };
        var queue = new Queue<Guid>([actorId]);
        while (queue.Count > 0)
            foreach (var child in children[queue.Dequeue()])
                if (result.Add(child)) queue.Enqueue(child);
        return result;
    }
}
