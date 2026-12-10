using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenHost.Contracts.Payloads;
using OpenHost.Panel.Data;
using OpenHost.Panel.Domain;
using OpenHost.Panel.Security;

namespace OpenHost.Panel.Api;

public record ServiceItemDto(Guid Id, string ItemType, string Name, ItemStatus Status, string? Error, JsonElement Properties, DateTimeOffset CreatedAt)
{
    public static ServiceItemDto From(ServiceItem i) =>
        new(i.Id, i.ItemType, i.Name, i.Status, i.Error, JsonDocument.Parse(i.PropertiesJson).RootElement.Clone(), i.CreatedAt);
}

public record PackageDetailDto(PackageDto Package, string PlanName, string? ServerName, string? ServerOs, bool ServerOnline,
    string? ServerIp, string SystemUser, string[] PhpVersions, string[] Features, QuotaUsageDto[] Quotas);

public record CreateWebsiteRequest(string Domain, string[]? Aliases, string? PhpVersion);
public record UpdateWebsiteRequest(string[]? Aliases, string? PhpVersion, bool Enabled, bool ForceHttps);
public record IssueSslRequest(bool ForceHttps);
public record CreateDatabaseRequest(string Name, string Password);
public record PasswordRequest(string Password);
public record CreateZoneRequest(string Zone);
public record UpdateZoneRequest(DnsRecord[] Records);
public record CreateFtpRequest(string Name, string Password, string? Folder);

public static class ProvisioningEndpoints
{
    public static void MapProvisioning(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/packages/{packageId:guid}").RequireAuthorization()
            .AddEndpointFilter(async (ctx, next) =>
            {
                // Every route here acts on one package: the caller must own it or sit above its customer.
                var http = ctx.HttpContext;
                var id = Guid.Parse((string)http.Request.RouteValues["packageId"]!);
                var db = http.RequestServices.GetRequiredService<PanelDbContext>();
                var acl = http.RequestServices.GetRequiredService<AccessControl>();
                var customer = await db.Packages.Where(p => p.Id == id).Select(p => (Guid?)p.CustomerId).FirstOrDefaultAsync();
                if (customer is null || !await acl.CanAccessUserAsync(http.User.Id(), http.User.Role(), customer.Value))
                    return Results.NotFound();
                try { return await next(ctx); }
                catch (ProvisioningException e) when (e.Status == 404) { return Results.NotFound(); }
                catch (ProvisioningException e)
                {
                    return Results.Problem(statusCode: e.Status, title: e.Message,
                        extensions: new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { [e.Field] = [e.Message] } });
                }
            });

        g.MapGet("/", async (Guid packageId, PanelDbContext db, QuotaService quotas) =>
        {
            var p = await db.Packages.Include(x => x.Plan).Include(x => x.Server).FirstAsync(x => x.Id == packageId);
            var caps = (p.Server?.Capabilities ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            return new PackageDetailDto(PackageDto.From(p), p.Plan!.Name, p.Server?.Name, p.Server?.Os, p.Server?.Status == ServerStatus.Online,
                (p.Server?.IpAddresses ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
                ProvisioningService.SystemUserFor(p.Id),
                caps.Where(c => c.StartsWith("php:")).Select(c => c[4..]).Order().ToArray(),
                caps.Where(c => !c.StartsWith("php:") && !c.StartsWith("system.")).ToArray(),
                (await quotas.GetUsageAsync(packageId)).ToArray());
        });

        g.MapGet("/items", async (Guid packageId, string? type, PanelDbContext db) =>
        {
            var q = db.ServiceItems.AsNoTracking().Where(i => i.PackageId == packageId && i.ParentItemId == null);
            if (!string.IsNullOrEmpty(type)) q = q.Where(i => i.ItemType == type);
            return (await q.OrderBy(i => i.Name).ToListAsync()).Select(ServiceItemDto.From);
        });

        g.MapPost("/websites", async (Guid packageId, CreateWebsiteRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Created(await svc.CreateWebsiteAsync(packageId, r.Domain ?? "", r.Aliases ?? [], Empty(r.PhpVersion), u.Id())));
        g.MapPut("/websites/{itemId:guid}", async (Guid packageId, Guid itemId, UpdateWebsiteRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Results.Ok(ServiceItemDto.From(await svc.UpdateWebsiteAsync(packageId, itemId, r.Aliases ?? [], Empty(r.PhpVersion), r.Enabled, r.ForceHttps, u.Id()))));
        g.MapPost("/websites/{itemId:guid}/ssl", async (Guid packageId, Guid itemId, IssueSslRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Results.Ok(ServiceItemDto.From(await svc.IssueSslAsync(packageId, itemId, r.ForceHttps, u.Id()))));
        g.MapDelete("/websites/{itemId:guid}", async (Guid packageId, Guid itemId, bool? removeFiles, ClaimsPrincipal u, ProvisioningService svc) =>
        {
            await svc.DeleteWebsiteAsync(packageId, itemId, removeFiles ?? false, u.Id());
            return Results.Accepted();
        });

        g.MapPost("/databases", async (Guid packageId, CreateDatabaseRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Created(await svc.CreateDatabaseAsync(packageId, r.Name ?? "", r.Password ?? "", u.Id())));
        g.MapPost("/databases/{itemId:guid}/password", async (Guid packageId, Guid itemId, PasswordRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Results.Ok(ServiceItemDto.From(await svc.ChangeDatabasePasswordAsync(packageId, itemId, r.Password ?? "", u.Id()))));
        g.MapDelete("/databases/{itemId:guid}", async (Guid packageId, Guid itemId, ClaimsPrincipal u, ProvisioningService svc) =>
        {
            await svc.DeleteDatabaseAsync(packageId, itemId, u.Id());
            return Results.Accepted();
        });

        g.MapPost("/dns-zones", async (Guid packageId, CreateZoneRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Created(await svc.CreateZoneAsync(packageId, r.Zone ?? "", u.Id())));
        g.MapPut("/dns-zones/{itemId:guid}", async (Guid packageId, Guid itemId, UpdateZoneRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Results.Ok(ServiceItemDto.From(await svc.UpdateZoneAsync(packageId, itemId, r.Records ?? [], u.Id()))));
        g.MapDelete("/dns-zones/{itemId:guid}", async (Guid packageId, Guid itemId, ClaimsPrincipal u, ProvisioningService svc) =>
        {
            await svc.DeleteZoneAsync(packageId, itemId, u.Id());
            return Results.Accepted();
        });

        g.MapPost("/ftp-accounts", async (Guid packageId, CreateFtpRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Created(await svc.CreateFtpAsync(packageId, r.Name ?? "", r.Password ?? "", r.Folder ?? "", u.Id())));
        g.MapPost("/ftp-accounts/{itemId:guid}/password", async (Guid packageId, Guid itemId, PasswordRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Results.Ok(ServiceItemDto.From(await svc.ChangeFtpPasswordAsync(packageId, itemId, r.Password ?? "", u.Id()))));
        g.MapDelete("/ftp-accounts/{itemId:guid}", async (Guid packageId, Guid itemId, ClaimsPrincipal u, ProvisioningService svc) =>
        {
            await svc.DeleteFtpAsync(packageId, itemId, u.Id());
            return Results.Accepted();
        });
    }

    private static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static IResult Created(ServiceItem i) => Results.Created($"/api/packages/{i.PackageId}/items/{i.Id}", ServiceItemDto.From(i));
}
