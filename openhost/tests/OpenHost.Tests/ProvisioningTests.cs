using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenHost.Contracts;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;
using OpenHost.Panel.Domain;
using OpenHost.Providers;

namespace OpenHost.Tests;

public class ProvisioningTests : IClassFixture<PanelFactory>
{
    private readonly PanelFactory _f;
    public ProvisioningTests(PanelFactory f) => _f = f;

    private record Setup(HttpClient Admin, HttpClient Customer, Guid PackageId, Dictionary<string, RecordingHandler> Handlers, TestAgent Agent);

    private async Task<Setup> SetupAsync(string tag, QuotaDto[] quotas, Func<JsonElement, JobOutcome>? webBehaviour = null)
    {
        var admin = await _f.LoginAsync();
        var handlers = new[]
        {
            JobTypes.WebSiteApply, JobTypes.WebSiteDelete, JobTypes.DbMySqlCreate, JobTypes.DbMySqlDelete, JobTypes.DbMySqlPassword,
            JobTypes.DnsZoneApply, JobTypes.DnsZoneDelete, JobTypes.FtpAccountApply, JobTypes.FtpAccountDelete,
        }.ToDictionary(t => t, t => new RecordingHandler(t, t == JobTypes.WebSiteApply ? webBehaviour : null));
        var agent = await TestAgent.StartAsync(_f, admin, $"web-{tag}", handlers.Values, ["php:8.3"]);

        var plan = (await (await admin.PostAsJsonAsync("/api/plans", new CreatePlanRequest($"plan-{tag}", agent.ServerId, quotas), Json.Options))
            .Content.ReadFromJsonAsync<PlanDto>(Json.Options))!;
        var cust = await _f.CreateUserAsync(admin, $"cust-{tag}", UserRole.Customer);
        var pkg = (await (await admin.PostAsJsonAsync("/api/packages", new CreatePackageRequest($"pkg-{tag}", cust.Id, plan.Id), Json.Options))
            .Content.ReadFromJsonAsync<PackageDto>(Json.Options))!;
        return new Setup(admin, await _f.LoginAsync($"cust-{tag}", "password-1234"), pkg.Id, handlers, agent);
    }

    private static async Task<ServiceItemDto> WaitItemAsync(HttpClient c, Guid pkg, Guid item, ItemStatus status) =>
        await Wait.ForAsync(async () =>
        {
            var items = await c.GetFromJsonAsync<ServiceItemDto[]>($"/api/packages/{pkg}/items", Json.Options);
            return items!.FirstOrDefault(i => i.Id == item && i.Status == status);
        });

    [Fact]
    public async Task Customer_creates_website_within_quota()
    {
        var s = await SetupAsync("web", [new QuotaDto(Quotas.WebSites, 1), new QuotaDto(Quotas.WebDomains, 3)]);
        await using var _ = s.Agent;

        var detail = await s.Customer.GetFromJsonAsync<PackageDetailDto>($"/api/packages/{s.PackageId}", Json.Options);
        Assert.Contains("8.3", detail!.PhpVersions);

        var resp = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/websites", new CreateWebsiteRequest("Example.VN", ["www.example.vn"], "8.3"), Json.Options);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var site = (await resp.Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!;
        Assert.Equal("example.vn", site.Name);
        await WaitItemAsync(s.Customer, s.PackageId, site.Id, ItemStatus.Active);

        var payload = JsonDocument.Parse(s.Handlers[JobTypes.WebSiteApply].Payloads.Single()).RootElement;
        Assert.Equal(ProvisioningService.SystemUserFor(s.PackageId), payload.GetProperty("systemUser").GetString());
        Assert.Equal(["example.vn", "www.example.vn"], payload.GetProperty("domains").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("8.3", payload.GetProperty("phpVersion").GetString());

        // Quota: one website only.
        var second = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/websites", new CreateWebsiteRequest("other.vn", null, null), Json.Options);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        // This server never reported a WAF, so it cannot be switched on.
        var noWaf = await s.Customer.PutAsJsonAsync($"/api/packages/{s.PackageId}/websites/{site.Id}", new UpdateWebsiteRequest([], "8.3", true, false, "on"), Json.Options);
        Assert.Equal(HttpStatusCode.Conflict, noWaf.StatusCode);
        var badWaf = await s.Customer.PutAsJsonAsync($"/api/packages/{s.PackageId}/websites/{site.Id}", new UpdateWebsiteRequest([], "8.3", true, false, "maybe"), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, badWaf.StatusCode);

        // PHP version the server does not have.
        var badPhp = await s.Customer.PutAsJsonAsync($"/api/packages/{s.PackageId}/websites/{site.Id}", new UpdateWebsiteRequest([], "5.6", true, false), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, badPhp.StatusCode);

        // Domains count against web.domains (3): primary + 2 aliases fits, a third alias does not.
        var tooMany = await s.Customer.PutAsJsonAsync($"/api/packages/{s.PackageId}/websites/{site.Id}",
            new UpdateWebsiteRequest(["www.example.vn", "shop.example.vn", "blog.example.vn"], "8.3", true, false), Json.Options);
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);

        // Delete removes the item (and its domains) once the agent confirms.
        var del = await s.Customer.DeleteAsync($"/api/packages/{s.PackageId}/websites/{site.Id}");
        Assert.Equal(HttpStatusCode.Accepted, del.StatusCode);
        await Wait.ForAsync(async () => (await s.Customer.GetFromJsonAsync<ServiceItemDto[]>($"/api/packages/{s.PackageId}/items", Json.Options))!.Length == 0 ? "gone" : null);
        var usage = await s.Customer.GetFromJsonAsync<QuotaUsageDto[]>($"/api/packages/{s.PackageId}/quotas", Json.Options);
        Assert.All(usage!, u => Assert.Equal(0, u.Used));
    }

    [Fact]
    public async Task A_domain_cannot_be_claimed_twice()
    {
        var a = await SetupAsync("dupa", [new QuotaDto(Quotas.WebSites, 5), new QuotaDto(Quotas.WebDomains, -1)]);
        await using var _a = a.Agent;
        var b = await SetupAsync("dupb", [new QuotaDto(Quotas.WebSites, 5), new QuotaDto(Quotas.WebDomains, -1)]);
        await using var _b = b.Agent;

        Assert.Equal(HttpStatusCode.Created, (await a.Customer.PostAsJsonAsync($"/api/packages/{a.PackageId}/websites", new CreateWebsiteRequest("taken.vn", null, null), Json.Options)).StatusCode);
        var clash = await b.Customer.PostAsJsonAsync($"/api/packages/{b.PackageId}/websites", new CreateWebsiteRequest("other.vn", ["taken.vn"], null), Json.Options);
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);

        // And customer B cannot see or touch A's package.
        Assert.Equal(HttpStatusCode.NotFound, (await b.Customer.GetAsync($"/api/packages/{a.PackageId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Customer.PostAsJsonAsync($"/api/packages/{a.PackageId}/websites", new CreateWebsiteRequest("x-y.vn", null, null), Json.Options)).StatusCode);
    }

    [Fact]
    public async Task Failed_job_marks_item_failed_with_the_agent_error()
    {
        var s = await SetupAsync("fail", [new QuotaDto(Quotas.WebSites, 1), new QuotaDto(Quotas.WebDomains, 1)], _ => JobOutcome.Fail("nginx: [emerg] boom"));
        await using var _ = s.Agent;
        var site = (await (await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/websites", new CreateWebsiteRequest("fail.vn", null, null), Json.Options))
            .Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!;
        var failed = await WaitItemAsync(s.Customer, s.PackageId, site.Id, ItemStatus.Failed);
        Assert.Contains("boom", failed.Error);
    }

    [Fact]
    public async Task Database_password_reaches_agent_but_is_not_kept()
    {
        var s = await SetupAsync("db", [new QuotaDto(Quotas.MySqlDatabases, 2)]);
        await using var _ = s.Agent;
        var resp = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/databases", new CreateDatabaseRequest("wp", "S3cure-pass-123"), Json.Options);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var item = (await resp.Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!;
        Assert.Equal($"{ProvisioningService.SystemUserFor(s.PackageId)}_wp", item.Name);
        await WaitItemAsync(s.Customer, s.PackageId, item.Id, ItemStatus.Active);

        Assert.Contains("S3cure-pass-123", s.Handlers[JobTypes.DbMySqlCreate].Payloads.Single());
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelDbContext>();
        var job = await db.Jobs.SingleAsync(j => j.ServiceItemId == item.Id);
        Assert.DoesNotContain("S3cure", job.PayloadJson);

        var weak = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/databases", new CreateDatabaseRequest("x", "short"), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        var inject = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/databases", new CreateDatabaseRequest("a`; DROP", "S3cure-pass-123"), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, inject.StatusCode);
    }

    [Fact]
    public async Task Dns_zone_starts_with_records_pointing_at_the_server_and_can_be_edited()
    {
        var s = await SetupAsync("dns", [new QuotaDto(Quotas.DnsZones, 1)]);
        await using var _ = s.Agent;
        var item = (await (await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/dns-zones", new CreateZoneRequest("zone-test.vn"), Json.Options))
            .Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!;
        await WaitItemAsync(s.Customer, s.PackageId, item.Id, ItemStatus.Active);

        var records = new[] { new Contracts.Payloads.DnsRecord("@", "A", "203.0.113.10"), new Contracts.Payloads.DnsRecord("@", "MX", "mail.zone-test.vn", 3600, 10) };
        var put = await s.Customer.PutAsJsonAsync($"/api/packages/{s.PackageId}/dns-zones/{item.Id}", new UpdateZoneRequest(records), Json.Options);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        await WaitItemAsync(s.Customer, s.PackageId, item.Id, ItemStatus.Active);
        Assert.Equal(2, s.Handlers[JobTypes.DnsZoneApply].Payloads.Count);
        Assert.Contains("203.0.113.10", s.Handlers[JobTypes.DnsZoneApply].Payloads.Last());

        var bad = await s.Customer.PutAsJsonAsync($"/api/packages/{s.PackageId}/dns-zones/{item.Id}", new UpdateZoneRequest([new("@", "PTR", "x")]), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Ftp_folder_must_stay_inside_the_hosting_space()
    {
        var s = await SetupAsync("ftp", [new QuotaDto(Quotas.FtpAccounts, 2)]);
        await using var _ = s.Agent;
        var escape = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/ftp-accounts", new CreateFtpRequest("dev", "S3cure-pass-123", "../../etc"), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, escape.StatusCode);
        var ok = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/ftp-accounts", new CreateFtpRequest("dev", "S3cure-pass-123", "example.vn/public_html"), Json.Options);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task Features_missing_from_the_plan_are_refused()
    {
        var s = await SetupAsync("noq", [new QuotaDto(Quotas.WebSites, 1)]);
        await using var _ = s.Agent;
        var resp = await s.Customer.PostAsJsonAsync($"/api/packages/{s.PackageId}/databases", new CreateDatabaseRequest("wp", "S3cure-pass-123"), Json.Options);
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
    }

    [Fact]
    public async Task Plan_places_databases_and_dns_on_dedicated_servers()
    {
        var admin = await _f.LoginAsync();
        var web = new[] { JobTypes.WebSiteApply, JobTypes.FtpAccountApply }.ToDictionary(t => t, t => new RecordingHandler(t));
        var dbh = new[] { JobTypes.DbMySqlCreate, JobTypes.DbMySqlDelete, JobTypes.DbMySqlPassword, JobTypes.DbMsSqlCreate }.ToDictionary(t => t, t => new RecordingHandler(t));
        var dns = new[] { JobTypes.DnsZoneApply }.ToDictionary(t => t, t => new RecordingHandler(t));
        await using var webAgent = await TestAgent.StartAsync(_f, admin, "roles-web", web.Values);
        await using var dbAgent = await TestAgent.StartAsync(_f, admin, "roles-db", dbh.Values);
        await using var dnsAgent = await TestAgent.StartAsync(_f, admin, "roles-dns", dns.Values);

        QuotaDto[] quotas = [new(Quotas.MySqlDatabases, 2), new(Quotas.MsSqlDatabases, 1), new(Quotas.DnsZones, 1), new(Quotas.WebSites, 1), new(Quotas.WebDomains, 2)];

        // A server that never offered MySQL cannot take that role.
        var wrong = await admin.PostAsJsonAsync("/api/plans", new CreatePlanRequest("roles-bad", webAgent.ServerId, quotas,
            [new PlanServiceDto(ServiceKinds.MySql, webAgent.ServerId)]), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var plan = (await (await admin.PostAsJsonAsync("/api/plans", new CreatePlanRequest("roles", webAgent.ServerId, quotas,
            [new PlanServiceDto(ServiceKinds.MySql, dbAgent.ServerId), new PlanServiceDto(ServiceKinds.MsSql, dbAgent.ServerId), new PlanServiceDto(ServiceKinds.Dns, dnsAgent.ServerId)]), Json.Options))
            .Content.ReadFromJsonAsync<PlanDto>(Json.Options))!;
        Assert.Equal(3, plan.Services.Length);
        var cust = await _f.CreateUserAsync(admin, "cust-roles", UserRole.Customer);
        var pkg = (await (await admin.PostAsJsonAsync("/api/packages", new CreatePackageRequest("pkg-roles", cust.Id, plan.Id), Json.Options))
            .Content.ReadFromJsonAsync<PackageDto>(Json.Options))!;
        var c = await _f.LoginAsync("cust-roles", "password-1234");

        var detail = (await c.GetFromJsonAsync<PackageDetailDto>($"/api/packages/{pkg.Id}", Json.Options))!;
        Assert.Equal(dbAgent.ServerId, detail.Servers.Single(x => x.Kind == ServiceKinds.MySql).ServerId);
        Assert.Equal(webAgent.ServerId, detail.Servers.Single(x => x.Kind == ServiceKinds.Web).ServerId);
        Assert.Contains(JobTypes.DbMySqlCreate, detail.Features);
        Assert.Contains(JobTypes.DnsZoneApply, detail.Features);

        // The database lands on the DB server, and its user may connect from the web server's addresses.
        var webIps = (await admin.GetFromJsonAsync<ServerDto>($"/api/servers/{webAgent.ServerId}", Json.Options))!.IpAddresses
            .Where(i => !System.Net.IPAddress.IsLoopback(System.Net.IPAddress.Parse(i))).ToArray();
        var created = await c.PostAsJsonAsync($"/api/packages/{pkg.Id}/databases", new CreateDatabaseRequest("app", "S3cure-pass-123"), Json.Options);
        if (webIps.Length == 0)
        {
            Assert.Equal(HttpStatusCode.Conflict, created.StatusCode); // no address known for the web server
            return;
        }
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!;
        await WaitItemAsync(c, pkg.Id, item.Id, ItemStatus.Active);
        var payload = JsonDocument.Parse(dbh[JobTypes.DbMySqlCreate].Payloads.Single()).RootElement;
        Assert.Equal(webIps, payload.GetProperty("hosts").EnumerateArray().Select(e => e.GetString()));
        Assert.NotEqual("localhost", item.Properties.GetProperty("host").GetString());

        // SQL Server databases go through the mssql jobs on their own server.
        var ms = await c.PostAsJsonAsync($"/api/packages/{pkg.Id}/databases", new CreateDatabaseRequest("shop", "S3cure-pass-123", "mssql"), Json.Options);
        Assert.Equal(HttpStatusCode.Created, ms.StatusCode);
        Assert.Equal(Quotas.MsSqlDatabases, (await ms.Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!.ItemType);
        await Wait.ForAsync(() => Task.FromResult(dbh[JobTypes.DbMsSqlCreate].Payloads.IsEmpty ? null : "ok"));

        // The DNS zone goes to the DNS server, but its default A record points at the web server.
        var zone = await c.PostAsJsonAsync($"/api/packages/{pkg.Id}/dns-zones", new CreateZoneRequest("roles-test.vn"), Json.Options);
        Assert.Equal(HttpStatusCode.Created, zone.StatusCode);
        var zonePayload = await Wait.ForAsync(() => Task.FromResult(dns[JobTypes.DnsZoneApply].Payloads.TryPeek(out var z) ? z : null));
        var a = JsonDocument.Parse(zonePayload).RootElement.GetProperty("records").EnumerateArray().First(r => r.GetProperty("type").GetString() == "A");
        Assert.Contains(a.GetProperty("content").GetString(), webIps);
    }

    [Fact]
    public async Task Customer_switches_waf_modes_on_a_server_that_offers_it()
    {
        var admin = await _f.LoginAsync();
        var web = new RecordingHandler(JobTypes.WebSiteApply);
        await using var agent = await TestAgent.StartAsync(_f, admin, "waf-web", [web], ["php:8.3", Capabilities.Waf]);
        var plan = (await (await admin.PostAsJsonAsync("/api/plans", new CreatePlanRequest("plan-waf", agent.ServerId, [new(Quotas.WebSites, 1), new(Quotas.WebDomains, 2)]), Json.Options))
            .Content.ReadFromJsonAsync<PlanDto>(Json.Options))!;
        var cust = await _f.CreateUserAsync(admin, "cust-waf", UserRole.Customer);
        var pkg = (await (await admin.PostAsJsonAsync("/api/packages", new CreatePackageRequest("pkg-waf", cust.Id, plan.Id), Json.Options))
            .Content.ReadFromJsonAsync<PackageDto>(Json.Options))!;
        var c = await _f.LoginAsync("cust-waf", "password-1234");
        Assert.Contains(Capabilities.Waf, (await c.GetFromJsonAsync<PackageDetailDto>($"/api/packages/{pkg.Id}", Json.Options))!.Features);

        var site = (await (await c.PostAsJsonAsync($"/api/packages/{pkg.Id}/websites", new CreateWebsiteRequest("waf-test.vn", null, "8.3"), Json.Options))
            .Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!;
        await WaitItemAsync(c, pkg.Id, site.Id, ItemStatus.Active);

        foreach (var mode in new[] { "detect", "on", "off" })
        {
            var r = await c.PutAsJsonAsync($"/api/packages/{pkg.Id}/websites/{site.Id}", new UpdateWebsiteRequest([], "8.3", true, false, mode), Json.Options);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var item = await WaitItemAsync(c, pkg.Id, site.Id, ItemStatus.Active);
            Assert.Equal(mode, item.Properties.GetProperty("waf").GetString());
            await Wait.ForAsync(() => Task.FromResult(web.Payloads.Any(p => JsonDocument.Parse(p).RootElement.GetProperty("waf").GetString() == mode) ? "ok" : null));
        }
        // Omitting the mode keeps it.
        await c.PutAsJsonAsync($"/api/packages/{pkg.Id}/websites/{site.Id}", new UpdateWebsiteRequest([], "8.3", true, false, "on"), Json.Options);
        await WaitItemAsync(c, pkg.Id, site.Id, ItemStatus.Active);
        await c.PutAsJsonAsync($"/api/packages/{pkg.Id}/websites/{site.Id}", new UpdateWebsiteRequest([], "8.3", false, false), Json.Options);
        var kept = await WaitItemAsync(c, pkg.Id, site.Id, ItemStatus.Active);
        Assert.Equal("on", kept.Properties.GetProperty("waf").GetString());
    }

    [Fact]
    public async Task Force_https_is_kept_only_where_the_web_server_can_redirect()
    {
        var admin = await _f.LoginAsync();
        var web = new RecordingHandler(JobTypes.WebSiteApply);
        var ssl = new RecordingHandler(JobTypes.WebSslIssue);
        // An IIS server without URL Rewrite: SSL yes, HTTP->HTTPS redirect no.
        await using var agent = await TestAgent.StartAsync(_f, admin, "iis-noredirect", [web, ssl], []);
        var plan = (await (await admin.PostAsJsonAsync("/api/plans", new CreatePlanRequest("plan-iis-ssl", agent.ServerId, [new(Quotas.WebSites, 1), new(Quotas.WebDomains, 2)]), Json.Options))
            .Content.ReadFromJsonAsync<PlanDto>(Json.Options))!;
        var cust = await _f.CreateUserAsync(admin, "cust-iis-ssl", UserRole.Customer);
        var pkg = (await (await admin.PostAsJsonAsync("/api/packages", new CreatePackageRequest("pkg-iis-ssl", cust.Id, plan.Id), Json.Options))
            .Content.ReadFromJsonAsync<PackageDto>(Json.Options))!;
        var c = await _f.LoginAsync("cust-iis-ssl", "password-1234");
        var site = (await (await c.PostAsJsonAsync($"/api/packages/{pkg.Id}/websites", new CreateWebsiteRequest("iis-ssl.vn", null, null), Json.Options))
            .Content.ReadFromJsonAsync<ServiceItemDto>(Json.Options))!;
        await WaitItemAsync(c, pkg.Id, site.Id, ItemStatus.Active);

        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"/api/packages/{pkg.Id}/websites/{site.Id}/ssl", new IssueSslRequest(true), Json.Options)).StatusCode);
        var item = await WaitItemAsync(c, pkg.Id, site.Id, ItemStatus.Active);
        Assert.True(item.Properties.GetProperty("tls").GetBoolean());
        Assert.False(item.Properties.GetProperty("forceHttps").GetBoolean());
        Assert.False(JsonDocument.Parse(ssl.Payloads.Single()).RootElement.GetProperty("forceHttps").GetBoolean());
    }
}
