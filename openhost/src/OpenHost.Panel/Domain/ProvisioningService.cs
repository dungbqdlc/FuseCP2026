using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenHost.Contracts;
using OpenHost.Contracts.Payloads;
using OpenHost.Panel.Agents;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Domain;

/// <summary>Thrown for requests the user can fix; mapped to HTTP 400/409 with this message.</summary>
public class ProvisioningException(string field, string message, int status = 400) : Exception(message)
{
    public string Field { get; } = field;
    public int Status { get; } = status;
}

public record WebsiteProps(string SiteId, string[] Domains, string? PhpVersion, bool Enabled, bool Tls, bool ForceHttps, string? Waf = null);
public record DatabaseProps(string User, string? Host = null);
public record DnsZoneProps(DnsRecord[] Records);
public record FtpProps(string Folder);

/// <summary>
/// Turns customer requests into service items + agent jobs. Each operation: validate, check quota,
/// record the item (status Provisioning), queue the job; the job result later flips the item to Active or Failed.
/// </summary>
public class ProvisioningService(PanelDbContext db, QuotaService quotas, JobService jobs)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Linux user / app pool identity for a package: stable, short, safe in every config file.</summary>
    public static string SystemUserFor(Guid packageId) => "oh" + packageId.ToString("N")[..12];
    public static string SiteIdFor(Guid itemId) => itemId.ToString("N")[..16];

    public static T Props<T>(ServiceItem i) => JsonSerializer.Deserialize<T>(i.PropertiesJson, Json)!;
    private static string ToJson<T>(T v) => JsonSerializer.Serialize(v, Json);

    private async Task<Package> PackageAsync(Guid packageId)
    {
        var pkg = await db.Packages.Include(p => p.Server).Include(p => p.Services).ThenInclude(s => s.Server)
            .FirstOrDefaultAsync(p => p.Id == packageId)
            ?? throw new ProvisioningException("package", "Package not found.", 404);
        if (pkg.Status != PackageStatus.Active) throw new ProvisioningException("package", "Package is not active.", 409);
        return pkg;
    }

    /// <summary>Server hosting a service kind for the package: its own placement, else the package's main server.</summary>
    public static Server? ServerFor(Package pkg, string kind) => pkg.Services.FirstOrDefault(s => s.Kind == kind)?.Server ?? pkg.Server;

    /// <summary>For creating new items: the package and the server that hosts this kind of service.</summary>
    public async Task<(Package Package, Server Server)> LoadAsync(Guid packageId, string kind)
    {
        var pkg = await PackageAsync(packageId);
        var server = ServerFor(pkg, kind)
            ?? throw new ProvisioningException("package", "Package has no server for this service. Ask your provider to assign one to the hosting plan.", 409);
        return (pkg, server);
    }

    /// <summary>For changing an existing item: it stays on the server it was created on, even if the plan moved since.</summary>
    private async Task<(Package Package, ServiceItem Item, Server Server)> LoadItemAsync(Guid packageId, Guid itemId, string type)
    {
        var pkg = await PackageAsync(packageId);
        var item = await ItemAsync(packageId, itemId, type);
        var server = (item.ServerId is { } sid ? await db.Servers.FindAsync(sid) : null)
            ?? throw new ProvisioningException("server", "The server this item lives on no longer exists.", 409);
        return (pkg, item, server);
    }

    private static string[] IpsOf(Server s) =>
        (s.IpAddresses ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(i => System.Net.IPAddress.TryParse(i, out var a) && !System.Net.IPAddress.IsLoopback(a)).ToArray();

    private static string? FirstIpv4(Server s) =>
        IpsOf(s).FirstOrDefault(i => System.Net.IPAddress.Parse(i).AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);

    private static void RequireCapability(Server s, string jobType, string what)
    {
        var caps = (s.Capabilities ?? "").Split(',');
        if (!caps.Contains(jobType)) throw new ProvisioningException("server", $"Server {s.Name} does not offer {what} yet.", 409);
    }

    private async Task RequireQuotaAsync(Guid packageId, string key, int count, string what)
    {
        // A quota missing from the plan means the feature is not included.
        var usage = (await quotas.GetUsageAsync(packageId)).FirstOrDefault(u => u.Key == key);
        if (usage is null || (usage.Limit != Quotas.Unlimited && usage.Used + count > usage.Limit))
            throw new ProvisioningException("quota", $"Your plan does not allow more {what}.", 409);
    }

    private async Task RequireFreeAsync(string itemType, string name, string what, Guid? exceptParent = null)
    {
        if (await db.ServiceItems.AnyAsync(i => i.ItemType == itemType && i.Name == name && (exceptParent == null || i.ParentItemId != exceptParent)))
            throw new ProvisioningException("name", $"{what} '{name}' is already in use.", 409);
    }

    private async Task<Job> SaveWithJobAsync(Server server, string type, object payload, Guid actor, ServiceItem item, bool sensitive = false, bool deletes = false)
    {
        var job = jobs.Create(server.Id, type, PayloadJson.Serialize(payload), actor, item.Id, sensitive, deletes);
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        jobs.Notify(server.Id);
        return job;
    }

    // ---------------- Websites ----------------

    public async Task<ServiceItem> CreateWebsiteAsync(Guid packageId, string domain, string[] aliases, string? php, Guid actor)
    {
        var (pkg, server) = await LoadAsync(packageId, ServiceKinds.Web);
        RequireCapability(server, JobTypes.WebSiteApply, "websites");
        var domains = NormalizeDomains(domain, aliases);
        ValidatePhp(server, php);
        await RequireQuotaAsync(pkg.Id, Quotas.WebSites, 1, "websites");
        await RequireQuotaAsync(pkg.Id, Quotas.WebDomains, domains.Length, "domains");
        foreach (var d in domains) await RequireFreeAsync(Quotas.WebDomains, d, "Domain");

        var site = new ServiceItem { PackageId = pkg.Id, ItemType = Quotas.WebSites, Name = domains[0], ServerId = server.Id };
        var props = new WebsiteProps(SiteIdFor(site.Id), domains, php, true, false, false);
        site.PropertiesJson = ToJson(props);
        db.ServiceItems.Add(site);
        foreach (var d in domains)
            db.ServiceItems.Add(new ServiceItem { PackageId = pkg.Id, ItemType = Quotas.WebDomains, Name = d, ParentItemId = site.Id, ServerId = server.Id, Status = ItemStatus.Active });
        await SaveWithJobAsync(server, JobTypes.WebSiteApply, ApplyPayload(pkg, props), actor, site);
        return site;
    }

    public async Task<ServiceItem> UpdateWebsiteAsync(Guid packageId, Guid itemId, string[] aliases, string? php, bool enabled, bool forceHttps, Guid actor, string? waf = null)
    {
        var (pkg, site, server) = await LoadItemAsync(packageId, itemId, Quotas.WebSites);
        var old = Props<WebsiteProps>(site);
        var domains = NormalizeDomains(old.Domains[0], aliases);
        ValidatePhp(server, php);
        waf = ValidateWaf(server, waf ?? old.Waf);

        var current = await db.ServiceItems.Where(i => i.ParentItemId == site.Id && i.ItemType == Quotas.WebDomains).ToListAsync();
        var added = domains.Except(current.Select(c => c.Name)).ToArray();
        if (added.Length > 0)
        {
            await RequireQuotaAsync(pkg.Id, Quotas.WebDomains, added.Length, "domains");
            foreach (var d in added) await RequireFreeAsync(Quotas.WebDomains, d, "Domain");
        }
        db.ServiceItems.RemoveRange(current.Where(c => !domains.Contains(c.Name)));
        foreach (var d in added)
            db.ServiceItems.Add(new ServiceItem { PackageId = pkg.Id, ItemType = Quotas.WebDomains, Name = d, ParentItemId = site.Id, ServerId = server.Id, Status = ItemStatus.Active });

        // New names are not on the certificate yet: TLS stays on, but the next "Issue SSL" covers them.
        var props = old with { Domains = domains, PhpVersion = php, Enabled = enabled, ForceHttps = forceHttps && CanRedirect(server), Waf = waf };
        site.PropertiesJson = ToJson(props);
        site.Status = ItemStatus.Provisioning;
        await SaveWithJobAsync(server, JobTypes.WebSiteApply, ApplyPayload(pkg, props), actor, site);
        return site;
    }

    public async Task<ServiceItem> IssueSslAsync(Guid packageId, Guid itemId, bool forceHttps, Guid actor)
    {
        var (pkg, site, server) = await LoadItemAsync(packageId, itemId, Quotas.WebSites);
        RequireCapability(server, JobTypes.WebSslIssue, "SSL certificates");
        forceHttps = forceHttps && CanRedirect(server); // IIS without URL Rewrite serves both
        var props = Props<WebsiteProps>(site) with { Tls = true, ForceHttps = forceHttps, Enabled = true };
        site.PropertiesJson = ToJson(props);
        site.Status = ItemStatus.Provisioning;
        await SaveWithJobAsync(server, JobTypes.WebSslIssue,
            new WebSslIssue(props.SiteId, SystemUserFor(pkg.Id), props.Domains, props.PhpVersion, forceHttps, props.Waf), actor, site);
        return site;
    }

    public async Task DeleteWebsiteAsync(Guid packageId, Guid itemId, bool removeFiles, Guid actor)
    {
        var (pkg, site, server) = await LoadItemAsync(packageId, itemId, Quotas.WebSites);
        var props = Props<WebsiteProps>(site);
        site.Status = ItemStatus.Deleting;
        await SaveWithJobAsync(server, JobTypes.WebSiteDelete, new WebSiteDelete(props.SiteId, SystemUserFor(pkg.Id), props.Domains[0], removeFiles), actor, site, deletes: true);
    }

    private static WebSiteApply ApplyPayload(Package pkg, WebsiteProps p) =>
        new(p.SiteId, SystemUserFor(pkg.Id), p.Domains, p.PhpVersion, p.Enabled, p.Tls, p.ForceHttps, p.Waf);

    private static string[] NormalizeDomains(string primary, string[] aliases)
    {
        var all = new[] { primary }.Concat(aliases ?? []).Select(d => d.Trim().TrimEnd('.').ToLowerInvariant()).Where(d => d.Length > 0).Distinct().ToArray();
        var bad = all.FirstOrDefault(d => !Names.IsDomain(d));
        if (bad is not null) throw new ProvisioningException("domain", $"'{bad}' is not a valid domain name.");
        if (all.Length > 50) throw new ProvisioningException("domain", "At most 50 domains per website.");
        return all;
    }

    /// <summary>Normalises the WAF mode; anything but "off" needs a server whose agent reported the "waf" capability.</summary>
    private static string ValidateWaf(Server server, string? waf)
    {
        waf = (waf ?? WafModes.Off).Trim().ToLowerInvariant();
        if (!WafModes.IsValid(waf)) throw new ProvisioningException("waf", "WAF mode must be off, detect or on.");
        if (waf != WafModes.Off && !(server.Capabilities ?? "").Split(',').Contains(Capabilities.Waf))
            throw new ProvisioningException("waf", $"Server {server.Name} does not offer a web application firewall.", 409);
        return waf;
    }

    private static bool CanRedirect(Server server) => (server.Capabilities ?? "").Split(',').Contains(Capabilities.HttpsRedirect);

    private static void ValidatePhp(Server server, string? php)
    {
        if (php is null) return;
        if (!(server.Capabilities ?? "").Split(',').Contains($"php:{php}"))
            throw new ProvisioningException("phpVersion", $"PHP {php} is not available on this server.");
    }

    // ---------------- Databases ----------------

    private sealed record DbEngine(string Kind, string ItemType, string Create, string Delete, string Password, string Label);
    private static readonly DbEngine MySqlEngine = new(ServiceKinds.MySql, Quotas.MySqlDatabases, JobTypes.DbMySqlCreate, JobTypes.DbMySqlDelete, JobTypes.DbMySqlPassword, "MySQL databases");
    private static readonly DbEngine MsSqlEngine = new(ServiceKinds.MsSql, Quotas.MsSqlDatabases, JobTypes.DbMsSqlCreate, JobTypes.DbMsSqlDelete, JobTypes.DbMsSqlPassword, "SQL Server databases");

    private static DbEngine EngineOf(string? engine) => (engine ?? ServiceKinds.MySql).ToLowerInvariant() switch
    {
        ServiceKinds.MySql => MySqlEngine,
        ServiceKinds.MsSql => MsSqlEngine,
        _ => throw new ProvisioningException("engine", "Engine must be 'mysql' or 'mssql'."),
    };
    private static DbEngine EngineOfItem(ServiceItem i) => i.ItemType == Quotas.MsSqlDatabases ? MsSqlEngine : MySqlEngine;

    /// <summary>
    /// Where the database user may connect from: "localhost" when the website is on the database server,
    /// otherwise the web server's addresses. Changing hosts on password change also repairs access after a move.
    /// </summary>
    private static string[] DbHostsFor(Package pkg, Server dbServer)
    {
        var web = ServerFor(pkg, ServiceKinds.Web);
        if (web is null || web.Id == dbServer.Id) return ["localhost"];
        var ips = IpsOf(web);
        if (ips.Length == 0) throw new ProvisioningException("server", $"Web server {web.Name} has not reported its IP addresses yet; try again once its agent is online.", 409);
        return ips;
    }

    /// <summary>The host name customers put in their app's connection settings.</summary>
    private static string DbConnectHost(Package pkg, Server dbServer)
    {
        var web = ServerFor(pkg, ServiceKinds.Web);
        if (web is null || web.Id == dbServer.Id) return "localhost";
        return FirstIpv4(dbServer) ?? IpsOf(dbServer).FirstOrDefault() ?? dbServer.Hostname ?? dbServer.Name;
    }

    public async Task<ServiceItem> CreateDatabaseAsync(Guid packageId, string suffix, string password, Guid actor, string? engine = null)
    {
        var e = EngineOf(engine);
        var (pkg, server) = await LoadAsync(packageId, e.Kind);
        RequireCapability(server, e.Create, e.Label);
        var name = $"{SystemUserFor(pkg.Id)}_{suffix?.Trim().ToLowerInvariant()}";
        if (!Names.IsDbName(name)) throw new ProvisioningException("name", "Use 1-17 lowercase letters, digits or '_'.");
        if (!Names.IsAcceptablePassword(password)) throw new ProvisioningException("password", "Password: 10-128 printable characters, no quotes or backslash.");
        await RequireQuotaAsync(pkg.Id, e.ItemType, 1, e.Label);
        await RequireFreeAsync(e.ItemType, name, "Database");
        var hosts = e == MySqlEngine ? DbHostsFor(pkg, server) : null;

        var item = new ServiceItem { PackageId = pkg.Id, ItemType = e.ItemType, Name = name, ServerId = server.Id,
            PropertiesJson = ToJson(new DatabaseProps(name, DbConnectHost(pkg, server))) };
        db.ServiceItems.Add(item);
        await SaveWithJobAsync(server, e.Create, new DbCreate(name, name, password, hosts), actor, item, sensitive: true);
        return item;
    }

    private async Task<(Package, ServiceItem, Server)> LoadDatabaseAsync(Guid packageId, Guid itemId)
    {
        var item = await db.ServiceItems.FirstOrDefaultAsync(i => i.Id == itemId && i.PackageId == packageId && (i.ItemType == Quotas.MySqlDatabases || i.ItemType == Quotas.MsSqlDatabases))
            ?? throw new ProvisioningException("item", "Not found.", 404);
        return await LoadItemAsync(packageId, itemId, item.ItemType);
    }

    public async Task<ServiceItem> ChangeDatabasePasswordAsync(Guid packageId, Guid itemId, string password, Guid actor)
    {
        var (pkg, item, server) = await LoadDatabaseAsync(packageId, itemId);
        var e = EngineOfItem(item);
        if (!Names.IsAcceptablePassword(password)) throw new ProvisioningException("password", "Password: 10-128 printable characters, no quotes or backslash.");
        var props = Props<DatabaseProps>(item);
        var hosts = e == MySqlEngine ? DbHostsFor(pkg, server) : null;
        item.PropertiesJson = ToJson(props with { Host = DbConnectHost(pkg, server) });
        item.Status = ItemStatus.Provisioning;
        await SaveWithJobAsync(server, e.Password, new DbPassword(props.User, password, item.Name, hosts), actor, item, sensitive: true);
        return item;
    }

    public async Task DeleteDatabaseAsync(Guid packageId, Guid itemId, Guid actor)
    {
        var (_, item, server) = await LoadDatabaseAsync(packageId, itemId);
        item.Status = ItemStatus.Deleting;
        await SaveWithJobAsync(server, EngineOfItem(item).Delete, new DbDelete(item.Name, Props<DatabaseProps>(item).User), actor, item, deletes: true);
    }

    // ---------------- DNS ----------------

    public async Task<ServiceItem> CreateZoneAsync(Guid packageId, string zone, Guid actor)
    {
        var (pkg, server) = await LoadAsync(packageId, ServiceKinds.Dns);
        RequireCapability(server, JobTypes.DnsZoneApply, "DNS");
        zone = zone.Trim().TrimEnd('.').ToLowerInvariant();
        if (!Names.IsDomain(zone)) throw new ProvisioningException("zone", $"'{zone}' is not a valid domain name.");
        await RequireQuotaAsync(pkg.Id, Quotas.DnsZones, 1, "DNS zones");
        await RequireFreeAsync(Quotas.DnsZones, zone, "Zone");

        var web = ServerFor(pkg, ServiceKinds.Web);
        var records = web is null ? [] : DefaultRecords(web);
        var item = new ServiceItem { PackageId = pkg.Id, ItemType = Quotas.DnsZones, Name = zone, ServerId = server.Id, PropertiesJson = ToJson(new DnsZoneProps(records)) };
        db.ServiceItems.Add(item);
        await SaveWithJobAsync(server, JobTypes.DnsZoneApply, new DnsZoneApply(zone, records), actor, item);
        return item;
    }

    public async Task<ServiceItem> UpdateZoneAsync(Guid packageId, Guid itemId, DnsRecord[] records, Guid actor)
    {
        var (_, item, server) = await LoadItemAsync(packageId, itemId, Quotas.DnsZones);
        if (records.Length > 500) throw new ProvisioningException("records", "At most 500 records per zone.");
        var allowed = new HashSet<string> { "A", "AAAA", "CNAME", "MX", "TXT", "SRV", "CAA", "NS" };
        var bad = records.FirstOrDefault(r => !allowed.Contains(r.Type.ToUpperInvariant()) || string.IsNullOrWhiteSpace(r.Content) || r.Ttl is < 60 or > 604800);
        if (bad is not null) throw new ProvisioningException("records", $"Record '{bad.Name} {bad.Type}' is not valid (types: {string.Join(", ", allowed)}; TTL 60-604800).");
        records = records.Select(r => r with { Type = r.Type.ToUpperInvariant(), Name = string.IsNullOrWhiteSpace(r.Name) ? "@" : r.Name.Trim() }).ToArray();
        item.PropertiesJson = ToJson(new DnsZoneProps(records));
        item.Status = ItemStatus.Provisioning;
        await SaveWithJobAsync(server, JobTypes.DnsZoneApply, new DnsZoneApply(item.Name, records), actor, item);
        return item;
    }

    public async Task DeleteZoneAsync(Guid packageId, Guid itemId, Guid actor)
    {
        var (_, item, server) = await LoadItemAsync(packageId, itemId, Quotas.DnsZones);
        item.Status = ItemStatus.Deleting;
        await SaveWithJobAsync(server, JobTypes.DnsZoneDelete, new DnsZoneDelete(item.Name), actor, item, deletes: true);
    }

    /// <summary>Points the apex and www at the web server (not the DNS server), like SolidCP's default DNS template.</summary>
    public static DnsRecord[] DefaultRecords(Server web)
    {
        var v4 = FirstIpv4(web);
        if (v4 is null) return [];
        return [new DnsRecord("@", "A", v4), new DnsRecord("www", "CNAME", "@")];
    }

    // ---------------- FTP ----------------

    public async Task<ServiceItem> CreateFtpAsync(Guid packageId, string suffix, string password, string folder, Guid actor)
    {
        var (pkg, server) = await LoadAsync(packageId, ServiceKinds.Web);
        RequireCapability(server, JobTypes.FtpAccountApply, "FTP");
        var user = $"{SystemUserFor(pkg.Id)}_{suffix?.Trim().ToLowerInvariant()}";
        if (!Names.IsFtpUser(user)) throw new ProvisioningException("name", "Use 1-17 lowercase letters, digits, '.', '_' or '-'.");
        // FTP accounts are local Windows users there, and those names stop at 20 characters.
        if (server.Os == AgentOs.Windows && user.Length > 20)
            throw new ProvisioningException("name", $"On Windows servers the FTP name part can be at most {20 - SystemUserFor(pkg.Id).Length - 1} characters.");
        if (!Names.IsAcceptablePassword(password)) throw new ProvisioningException("password", "Password: 10-128 printable characters, no quotes or backslash.");
        folder = (folder ?? "").Trim().Trim('/');
        if (folder != "" && !Names.IsSafeSubPath(folder)) throw new ProvisioningException("folder", "Folder must be a relative path inside your hosting space.");
        await RequireQuotaAsync(pkg.Id, Quotas.FtpAccounts, 1, "FTP accounts");
        await RequireFreeAsync(Quotas.FtpAccounts, user, "FTP account");

        var item = new ServiceItem { PackageId = pkg.Id, ItemType = Quotas.FtpAccounts, Name = user, ServerId = server.Id, PropertiesJson = ToJson(new FtpProps(folder)) };
        db.ServiceItems.Add(item);
        await SaveWithJobAsync(server, JobTypes.FtpAccountApply, new FtpAccountApply(user, password, SystemUserFor(pkg.Id), folder), actor, item, sensitive: true);
        return item;
    }

    public async Task<ServiceItem> ChangeFtpPasswordAsync(Guid packageId, Guid itemId, string password, Guid actor)
    {
        var (pkg, item, server) = await LoadItemAsync(packageId, itemId, Quotas.FtpAccounts);
        if (!Names.IsAcceptablePassword(password)) throw new ProvisioningException("password", "Password: 10-128 printable characters, no quotes or backslash.");
        item.Status = ItemStatus.Provisioning;
        await SaveWithJobAsync(server, JobTypes.FtpAccountApply, new FtpAccountApply(item.Name, password, SystemUserFor(pkg.Id), Props<FtpProps>(item).Folder), actor, item, sensitive: true);
        return item;
    }

    public async Task DeleteFtpAsync(Guid packageId, Guid itemId, Guid actor)
    {
        var (_, item, server) = await LoadItemAsync(packageId, itemId, Quotas.FtpAccounts);
        item.Status = ItemStatus.Deleting;
        await SaveWithJobAsync(server, JobTypes.FtpAccountDelete, new FtpAccountDelete(item.Name), actor, item, deletes: true);
    }

    private async Task<ServiceItem> ItemAsync(Guid packageId, Guid itemId, string type) =>
        await db.ServiceItems.FirstOrDefaultAsync(i => i.Id == itemId && i.PackageId == packageId && i.ItemType == type)
        ?? throw new ProvisioningException("item", "Not found.", 404);
}
