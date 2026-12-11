using Microsoft.EntityFrameworkCore;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Domain;

public class QuotaService(PanelDbContext db)
{
    public async Task<List<QuotaUsageDto>> GetUsageAsync(Guid packageId, CancellationToken ct = default)
    {
        var pkg = await db.Packages.Include(p => p.Plan!).ThenInclude(p => p.Quotas).FirstAsync(p => p.Id == packageId, ct);
        var counts = await db.ServiceItems.Where(i => i.PackageId == packageId)
            .GroupBy(i => i.ItemType).Select(g => new { g.Key, Count = g.LongCount() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return pkg.Plan!.Quotas.OrderBy(q => q.QuotaKey)
            .Select(q => new QuotaUsageDto(q.QuotaKey, q.Limit, counts.GetValueOrDefault(q.QuotaKey)))
            .ToList();
    }

    /// <summary>
    /// Checks whether a package may add one more item of <paramref name="quotaKey"/>.
    /// A quota missing from the plan counts as disabled. Provisioning endpoints (phase 1) call this
    /// inside the same transaction that inserts the item.
    /// </summary>
    public async Task<bool> CanAddAsync(Guid packageId, string quotaKey, CancellationToken ct = default)
    {
        var limit = await db.Packages.Where(p => p.Id == packageId)
            .SelectMany(p => p.Plan!.Quotas).Where(q => q.QuotaKey == quotaKey)
            .Select(q => (long?)q.Limit).FirstOrDefaultAsync(ct);
        if (limit is null) return false;
        var used = await db.ServiceItems.LongCountAsync(i => i.PackageId == packageId && i.ItemType == quotaKey, ct);
        return Quotas.Allows(limit.Value, used);
    }
}
