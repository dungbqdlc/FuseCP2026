using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;

namespace OpenHost.Tests;

/// <summary>Runs the real panel in memory on a throwaway SQLite database.</summary>
public sealed class PanelFactory : WebApplicationFactory<OpenHost.Panel.PanelOptions>
{
    public const string AdminPassword = "admin-password-123";
    public const string ClientCertHeader = "X-Test-Client-Cert";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "openhost-tests-" + Guid.NewGuid().ToString("N"));
    public string DataDir => Path.Combine(_dir, "data");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_dir);
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:Provider", "sqlite");
        builder.UseSetting("ConnectionStrings:Panel", $"Data Source={Path.Combine(_dir, "panel.sqlite")}");
        builder.UseSetting("Panel:DataDir", Path.Combine(_dir, "data"));
        builder.UseSetting("Panel:Jwt:Key", "test-signing-key-0123456789abcdef0123456789");
        builder.UseSetting("Panel:Bootstrap:AdminPassword", AdminPassword);
        builder.UseSetting("Panel:AgentHeartbeatSeconds", "5");
        builder.UseSetting("Panel:LoginAttemptsPerMinute", "10000");
        OpenHost.Panel.Agents.AgentGatewayService.DispatchPoll = TimeSpan.FromMilliseconds(200);

        // TestServer has no TLS, so tests hand the client certificate over in a header.
        builder.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new ClientCertFilter()));
    }

    private sealed class ClientCertFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nextMw) =>
            {
                if (ctx.Request.Headers.TryGetValue(ClientCertHeader, out var b64))
                    ctx.Connection.ClientCertificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(b64!));
                await nextMw(ctx);
            });
            next(app);
        };
    }

    public async Task<HttpClient> LoginAsync(string username = "admin", string password = AdminPassword)
    {
        var client = CreateClient();
        var resp = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(username, password));
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<LoginResponse>(Json.Options);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.AccessToken);
        return client;
    }

    public async Task<UserDto> CreateUserAsync(HttpClient as_, string username, UserRole role, Guid? parentId = null)
    {
        var resp = await as_.PostAsJsonAsync("/api/users", new CreateUserRequest(username, "password-1234", null, role, parentId), Json.Options);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<UserDto>(Json.Options))!;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }
}

public static class Json
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}

/// <summary>Adds the test client-certificate header to every request (stands in for mTLS).</summary>
public sealed class ClientCertHandler(X509Certificate2 cert, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Add(PanelFactory.ClientCertHeader, Convert.ToBase64String(cert.RawData));
        return base.SendAsync(request, ct);
    }
}
