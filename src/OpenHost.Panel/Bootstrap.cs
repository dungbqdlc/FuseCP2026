using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenHost.Panel.Data;
using OpenHost.Panel.Security;

namespace OpenHost.Panel;

public static class Bootstrap
{
    public static async Task InitializeAsync(IServiceProvider services, string dbProvider)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelDbContext>();
        var log = scope.ServiceProvider.GetRequiredService<ILogger<PanelDbContext>>();

        if (dbProvider == "sqlite") await db.Database.EnsureCreatedAsync();
        else await db.Database.MigrateAsync();

        // Agents that were online when the panel stopped are offline until they reconnect.
        await db.Servers.Where(s => s.Status == ServerStatus.Online)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ServerStatus.Offline));

        if (!await db.Users.AnyAsync())
        {
            var opts = scope.ServiceProvider.GetRequiredService<IOptions<PanelOptions>>().Value.Bootstrap;
            if (string.IsNullOrEmpty(opts.AdminPassword))
            {
                log.LogWarning("No users exist. Set Panel:Bootstrap:AdminPassword to create the first admin.");
                return;
            }
            var hashing = scope.ServiceProvider.GetRequiredService<PasswordHashing>();
            db.Users.Add(new User { Username = opts.AdminUsername, Role = UserRole.Admin, PasswordHash = hashing.Hash(opts.AdminPassword) });
            await db.SaveChangesAsync();
            log.LogInformation("Created bootstrap admin '{User}'", opts.AdminUsername);
        }
    }
}
