using System.Net;
using System.Net.Http.Json;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;
using OpenHost.Panel.Domain;

namespace OpenHost.Tests;

public class ApiTests : IClassFixture<PanelFactory>
{
    private readonly PanelFactory _f;
    public ApiTests(PanelFactory f) => _f = f;

    [Fact]
    public async Task Login_rejects_wrong_password()
    {
        var resp = await _f.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest("admin", "nope-nope-nope"));
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Api_requires_a_token()
    {
        var resp = await _f.CreateClient().GetAsync("/api/servers");
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Bootstrap_admin_can_log_in()
    {
        var admin = await _f.LoginAsync();
        var me = await admin.GetFromJsonAsync<UserDto>("/api/me", Json.Options);
        Assert.Equal("admin", me!.Username);
        Assert.Equal(UserRole.Admin, me.Role);
    }

    [Fact]
    public async Task Reseller_sees_only_their_own_subtree()
    {
        var admin = await _f.LoginAsync();
        var r1 = await _f.CreateUserAsync(admin, "reseller-a", UserRole.Reseller);
        await _f.CreateUserAsync(admin, "reseller-b", UserRole.Reseller);

        var asR1 = await _f.LoginAsync("reseller-a", "password-1234");
        var cust = await _f.CreateUserAsync(asR1, "cust-of-a", UserRole.Customer);
        Assert.Equal(r1.Id, cust.ParentId);

        var visible = (await asR1.GetFromJsonAsync<UserDto[]>("/api/users", Json.Options))!.Select(u => u.Username).ToHashSet();
        Assert.Contains("reseller-a", visible);
        Assert.Contains("cust-of-a", visible);
        Assert.DoesNotContain("reseller-b", visible);
        Assert.DoesNotContain("admin", visible);

        var asR2 = await _f.LoginAsync("reseller-b", "password-1234");
        Assert.Equal(HttpStatusCode.NotFound, (await asR2.GetAsync($"/api/users/{cust.Id}")).StatusCode);
        var steal = await asR2.PostAsJsonAsync("/api/users",
            new CreateUserRequest("sneaky", "password-1234", null, UserRole.Customer, cust.Id), Json.Options);
        Assert.Equal(HttpStatusCode.Forbidden, steal.StatusCode);
    }

    [Fact]
    public async Task Reseller_cannot_create_admins_and_customers_cannot_manage_users()
    {
        var admin = await _f.LoginAsync();
        await _f.CreateUserAsync(admin, "reseller-c", UserRole.Reseller);
        var asR = await _f.LoginAsync("reseller-c", "password-1234");
        var resp = await asR.PostAsJsonAsync("/api/users", new CreateUserRequest("evil-admin", "password-1234", null, UserRole.Admin, null), Json.Options);
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);

        await _f.CreateUserAsync(asR, "cust-c", UserRole.Customer);
        var asC = await _f.LoginAsync("cust-c", "password-1234");
        Assert.Equal(HttpStatusCode.Forbidden, (await asC.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await asC.GetAsync("/api/servers")).StatusCode);
    }

    [Fact]
    public async Task Package_reports_quota_usage_from_its_plan()
    {
        var admin = await _f.LoginAsync();
        await _f.CreateUserAsync(admin, "reseller-q", UserRole.Reseller);
        var asR = await _f.LoginAsync("reseller-q", "password-1234");
        var cust = await _f.CreateUserAsync(asR, "cust-q", UserRole.Customer);

        var planResp = await asR.PostAsJsonAsync("/api/plans",
            new CreatePlanRequest("Basic", null, [new QuotaDto(Quotas.WebSites, 3), new QuotaDto(Quotas.MySqlDatabases, Quotas.Unlimited)]), Json.Options);
        Assert.Equal(HttpStatusCode.Created, planResp.StatusCode);
        var plan = (await planResp.Content.ReadFromJsonAsync<PlanDto>(Json.Options))!;

        var pkgResp = await asR.PostAsJsonAsync("/api/packages", new CreatePackageRequest("cust-q basic", cust.Id, plan.Id), Json.Options);
        Assert.Equal(HttpStatusCode.Created, pkgResp.StatusCode);
        var pkg = (await pkgResp.Content.ReadFromJsonAsync<PackageDto>(Json.Options))!;

        var asC = await _f.LoginAsync("cust-q", "password-1234");
        var usage = (await asC.GetFromJsonAsync<QuotaUsageDto[]>($"/api/packages/{pkg.Id}/quotas", Json.Options))!;
        Assert.Contains(usage, u => u.Key == Quotas.WebSites && u.Limit == 3 && u.Used == 0);

        var badPlan = await asR.PostAsJsonAsync("/api/plans", new CreatePlanRequest("Bad", null, [new QuotaDto("made.up", 1)]), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, badPlan.StatusCode);
    }

    [Fact]
    public async Task Reseller_cannot_sell_another_resellers_plan()
    {
        var admin = await _f.LoginAsync();
        await _f.CreateUserAsync(admin, "reseller-x", UserRole.Reseller);
        await _f.CreateUserAsync(admin, "reseller-y", UserRole.Reseller);
        var asX = await _f.LoginAsync("reseller-x", "password-1234");
        var asY = await _f.LoginAsync("reseller-y", "password-1234");
        var plan = (await (await asX.PostAsJsonAsync("/api/plans", new CreatePlanRequest("X plan", null, []), Json.Options))
            .Content.ReadFromJsonAsync<PlanDto>(Json.Options))!;
        var custY = await _f.CreateUserAsync(asY, "cust-y", UserRole.Customer);

        var resp = await asY.PostAsJsonAsync("/api/packages", new CreatePackageRequest("p", custY.Id, plan.Id), Json.Options);
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Theory]
    [InlineData(-1, 1000, true)]
    [InlineData(3, 2, true)]
    [InlineData(3, 3, false)]
    [InlineData(0, 0, false)]
    public void Quota_limits(long limit, long used, bool allowed) => Assert.Equal(allowed, Quotas.Allows(limit, used));

    [Fact]
    public async Task Agent_binaries_without_extension_are_downloadable()
    {
        var client = _f.CreateClient(); // starts the panel, which creates the downloads folder
        Directory.CreateDirectory(Path.Combine(_f.DataDir, "downloads"));
        await File.WriteAllBytesAsync(Path.Combine(_f.DataDir, "downloads", "openhost-agent-linux-x64"), [0x7f, (byte)'E', (byte)'L', (byte)'F']);
        var resp = await client.GetAsync("/downloads/openhost-agent-linux-x64");
        Assert.Equal(System.Net.HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("application/octet-stream", resp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(4, (await resp.Content.ReadAsByteArrayAsync()).Length);
    }
}
