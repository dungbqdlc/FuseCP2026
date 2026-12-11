using OpenHost.Panel.Data;

namespace OpenHost.Panel.Api;

public class Audit(PanelDbContext db)
{
    public async Task WriteAsync(Guid? userId, string action, string? target = null, string? details = null)
    {
        db.Audit.Add(new AuditEntry { UserId = userId, Action = action, Target = target, Details = details });
        await db.SaveChangesAsync();
    }
}
