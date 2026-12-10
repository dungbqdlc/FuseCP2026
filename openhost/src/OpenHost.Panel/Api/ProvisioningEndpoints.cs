using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenHost.Contracts;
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

/// <summary>Server behind one service kind of a package.</summary>
public record PackageServerDto(string Kind, Guid ServerId, string ServerName, string? Os, bool Online, string? Ip);

/// <remarks>Server* fields describe the web server (or main server); <see cref="Servers"/> lists every kind.</remarks>
public record PackageDetailDto(PackageDto Package, string PlanName, string? ServerName, string? ServerOs, bool ServerOnline,
    string? ServerIp, string SystemUser, string[] PhpVersions, string[] Features, QuotaUsageDto[] Quotas, PackageServerDto[] Servers);

public record CreateWebsiteRequest(string Domain, string[]? Aliases, string? PhpVersion);
/// <param name="Waf">"off", "detect" (log only) or "on" (block); null keeps the current mode.</param>
public record UpdateWebsiteRequest(string[]? Aliases, string? PhpVersion, bool Enabled, bool ForceHttps, string? Waf = null);
public record IssueSslRequest(bool ForceHttps);
/// <param name="Engine">"mysql" (default) or "mssql".</param>
public record CreateDatabaseRequest(string Name, string Password, string? Engine = null);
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
            var p = await db.Packages.Include(x => x.Plan).Include(x => x.Server).Include(x => x.Services).ThenInclude(x => x.Server)
                .AsNoTracking().FirstAsync(x => x.Id == packageId);
            static string[] Caps(Server? s) => (s?.Capabilities ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            static string? Ip(Server? s) => (s?.IpAddresses ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

            var servers = ServiceKinds.All
                .Select(k => (Kind: k, Server: ProvisioningService.ServerFor(p, k)))
                // Explicit placements always show; the main server only for roles it actually offers.
                .Where(x => x.Server is not null && (p.Services.Any(sv => sv.Kind == x.Kind) || ServiceKinds.RolesOf(x.Server.Capabilities).Contains(x.Kind)))
                .Select(x => new PackageServerDto(x.Kind, x.Server!.Id, x.Server.Name, x.Server.Os, x.Server.Status == ServerStatus.Online, Ip(x.Server)))
                .ToArray();
            // A feature counts only when the server responsible for that kind of service offers it.
            string[] features = servers
                .SelectMany(sv => Caps(ProvisioningService.ServerFor(p, sv.Kind)).Where(c => c.Contains('.') && !c.StartsWith("system.") && !c.StartsWith("php:") && ServiceKinds.OfJob(c) == sv.Kind))
                .Distinct().Order().ToArray();
            var web = ProvisioningService.ServerFor(p, ServiceKinds.Web);
            if (Caps(web).Contains(Capabilities.Waf)) features = [.. features, Capabilities.Waf];
            return new PackageDetailDto(PackageDto.From(p), p.Plan!.Name, web?.Name, web?.Os, web?.Status == ServerStatus.Online, Ip(web),
                ProvisioningService.SystemUserFor(p.Id),
                Caps(web).Where(c => c.StartsWith("php:")).Select(c => c[4..]).Order().ToArray(),
                features, (await quotas.GetUsageAsync(packageId)).ToArray(), servers);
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
            Results.Ok(ServiceItemDto.From(await svc.UpdateWebsiteAsync(packageId, itemId, r.Aliases ?? [], Empty(r.PhpVersion), r.Enabled, r.ForceHttps, u.Id(), r.Waf))));
        g.MapPost("/websites/{itemId:guid}/ssl", async (Guid packageId, Guid itemId, IssueSslRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Results.Ok(ServiceItemDto.From(await svc.IssueSslAsync(packageId, itemId, r.ForceHttps, u.Id()))));
        g.MapDelete("/websites/{itemId:guid}", async (Guid packageId, Guid itemId, bool? removeFiles, ClaimsPrincipal u, ProvisioningService svc) =>
        {
            await svc.DeleteWebsiteAsync(packageId, itemId, removeFiles ?? false, u.Id());
            return Results.Accepted();
        });

        g.MapPost("/databases", async (Guid packageId, CreateDatabaseRequest r, ClaimsPrincipal u, ProvisioningService svc) =>
            Created(await svc.CreateDatabaseAsync(packageId, r.Name ?? "", r.Password ?? "", u.Id(), r.Engine)));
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
