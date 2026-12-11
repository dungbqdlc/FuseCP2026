using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OpenHost.Panel.Data;
using OpenHost.Panel.Domain;
using OpenHost.Panel.Security;

namespace OpenHost.Panel.Api;

public static class PlanEndpoints
{
    public static void MapPlansAndPackages(this IEndpointRouteBuilder app)
    {
        var plans = app.MapGroup("/api/plans").RequireAuthorization(Policies.Seller);

        plans.MapGet("/", async (ClaimsPrincipal p, PanelDbContext db, AccessControl acl) =>
        {
            var subtree = await acl.SubtreeAsync(p.Id(), p.Role());
            var q = db.Plans.Include(x => x.Quotas).Include(x => x.Services).AsNoTracking();
            if (subtree is not null) q = q.Where(x => subtree.Contains(x.OwnerId));
            return (await q.OrderBy(x => x.Name).ToListAsync()).Select(PlanDto.From);
        });

        plans.MapPost("/", async (CreatePlanRequest req, ClaimsPrincipal p, PanelDbContext db, Audit audit) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Validation.Problem("name", "Required.");
            var unknown = req.Quotas.FirstOrDefault(q => !Quotas.IsKnown(q.Key));
            if (unknown is not null) return Validation.Problem("quotas", $"Unknown quota '{unknown.Key}'.");
            if (req.Quotas.Any(q => q.Limit < Quotas.Unlimited)) return Validation.Problem("quotas", "Limit must be -1 (unlimited) or more.");
            if (req.Quotas.Select(q => q.Key).Distinct().Count() != req.Quotas.Length) return Validation.Problem("quotas", "Duplicate quota.");
            // Only admins choose servers; a reseller's plans inherit placement from the admin later.
            if (req.ServerId is not null && p.Role() != UserRole.Admin) return Results.Forbid();
            if (req.ServerId is { } sid && !await db.Servers.AnyAsync(s => s.Id == sid)) return Validation.Problem("serverId", "Server not found.");
            var services = req.Services ?? [];
            if (services.Length > 0 && p.Role() != UserRole.Admin) return Results.Forbid();
            if (services.FirstOrDefault(s => !ServiceKinds.IsKnown(s.Kind)) is { } badKind)
                return Validation.Problem("services", $"Unknown service '{badKind.Kind}'. Use: {string.Join(", ", ServiceKinds.All)}.");
            if (services.Select(s => s.Kind).Distinct().Count() != services.Length) return Validation.Problem("services", "Each service can be placed once.");
            foreach (var svc in services)
            {
                var server = await db.Servers.FindAsync(svc.ServerId);
                if (server is null) return Validation.Problem("services", $"Server for '{svc.Kind}' not found.");
                // A server whose agent already reported in must actually offer the role; new servers are trusted.
                if (!string.IsNullOrEmpty(server.Capabilities) && !ServiceKinds.RolesOf(server.Capabilities).Contains(svc.Kind))
                    return Validation.Problem("services", $"Server {server.Name} does not offer '{svc.Kind}'.");
            }

            var plan = new HostingPlan
            {
                Name = req.Name.Trim(),
                OwnerId = p.Id(),
                ServerId = req.ServerId,
                Quotas = req.Quotas.Select(q => new PlanQuota { QuotaKey = q.Key, Limit = q.Limit }).ToList(),
                Services = services.Select(s => new PlanService { Kind = s.Kind, ServerId = s.ServerId }).ToList(),
            };
            db.Plans.Add(plan);
            await db.SaveChangesAsync();
            await audit.WriteAsync(p.Id(), "plan.create", plan.Name);
            return Results.Created($"/api/plans/{plan.Id}", PlanDto.From(plan));
        });

        var packages = app.MapGroup("/api/packages").RequireAuthorization();

        packages.MapGet("/", async (ClaimsPrincipal p, PanelDbContext db, AccessControl acl) =>
        {
            var subtree = await acl.SubtreeAsync(p.Id(), p.Role());
            var q = db.Packages.AsNoTracking();
            if (subtree is not null) q = q.Where(x => subtree.Contains(x.CustomerId));
            return (await q.OrderBy(x => x.Name).ToListAsync()).Select(PackageDto.From);
        });

        packages.MapPost("/", async (CreatePackageRequest req, ClaimsPrincipal p, PanelDbContext db, AccessControl acl, Audit audit) =>
        {
            var actor = p.Id();
            var role = p.Role();
            if (role == UserRole.Customer) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(req.Name)) return Validation.Problem("name", "Required.");
            if (!await acl.CanAccessUserAsync(actor, role, req.CustomerId)) return Results.Forbid();
            var plan = await db.Plans.Include(x => x.Services).FirstOrDefaultAsync(x => x.Id == req.PlanId);
            if (plan is null || (role != UserRole.Admin && plan.OwnerId != actor)) return Validation.Problem("planId", "Plan not found.");
            if (!await db.Users.AnyAsync(u => u.Id == req.CustomerId)) return Validation.Problem("customerId", "Customer not found.");

            var pkg = new Package
            {
                Name = req.Name.Trim(), CustomerId = req.CustomerId, PlanId = plan.Id, ServerId = plan.ServerId,
                Services = plan.Services.Select(s => new PackageService { Kind = s.Kind, ServerId = s.ServerId }).ToList(),
            };
            db.Packages.Add(pkg);
            await db.SaveChangesAsync();
            await audit.WriteAsync(actor, "package.create", pkg.Name);
            return Results.Created($"/api/packages/{pkg.Id}", PackageDto.From(pkg));
        });

        packages.MapGet("/{id:guid}/quotas", async (Guid id, ClaimsPrincipal p, PanelDbContext db, AccessControl acl, QuotaService quotas) =>
        {
            var pkg = await db.Packages.FindAsync(id);
            if (pkg is null || !await acl.CanAccessUserAsync(p.Id(), p.Role(), pkg.CustomerId)) return Results.NotFound();
            return Results.Ok(await quotas.GetUsageAsync(id));
        });
    }
}
