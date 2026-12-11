using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenHost.Panel;
using OpenHost.Panel.Agents;
using OpenHost.Panel.Api;
using OpenHost.Panel.Data;
using OpenHost.Panel.Domain;
using OpenHost.Panel.Security;

var builder = WebApplication.CreateBuilder(args);
var panel = builder.Configuration.GetSection(PanelOptions.Section).Get<PanelOptions>() ?? new PanelOptions();
builder.Services.Configure<PanelOptions>(builder.Configuration.GetSection(PanelOptions.Section));

if (panel.Jwt.Key.Length < 32)
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("Panel:Jwt:Key must be at least 32 characters.");
    panel.Jwt.Key = "development-only-signing-key-change-me-0123456789";
    builder.Services.PostConfigure<PanelOptions>(o => o.Jwt.Key = panel.Jwt.Key);
}

// Database: PostgreSQL in production, SQLite for local development and tests.
var dbProvider = builder.Configuration["Database:Provider"] ?? "postgres";
var connectionString = builder.Configuration.GetConnectionString("Panel") ?? "Host=localhost;Database=openhost;Username=openhost;Password=openhost";
builder.Services.AddDbContext<PanelDbContext>(o =>
{
    if (dbProvider == "sqlite") o.UseSqlite(connectionString);
    else o.UseNpgsql(connectionString);
});

// Agents authenticate with client certificates on the same HTTPS endpoint the UI uses.
// The certificate is optional at the TLS layer and checked against our CA in AgentGatewayService.
builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(https =>
{
    https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
    https.AllowAnyClientCertificate();
}));

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = true;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = panel.Jwt.Issuer,
            ValidAudience = panel.Jwt.Issuer,
            IssuerSigningKey = TokenService.SigningKey(panel.Jwt.Key),
            ClockSkew = TimeSpan.FromMinutes(1),
        };
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Admin, p => p.RequireRole(nameof(UserRole.Admin)))
    .AddPolicy(Policies.Seller, p => p.RequireRole(nameof(UserRole.Admin), nameof(UserRole.Reseller)));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = panel.LoginAttemptsPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddDataProtection()
    .SetApplicationName("OpenHost.Panel")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetFullPath(panel.DataDir), "keys")));
builder.Services.AddGrpc();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<CertificateAuthority>();
builder.Services.AddSingleton<AgentSessions>();
builder.Services.AddSingleton<AgentBundle>();
builder.Services.AddSingleton<PasswordHashing>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<AccessControl>();
builder.Services.AddScoped<JobService>();
builder.Services.AddScoped<QuotaService>();
builder.Services.AddScoped<ProvisioningService>();
builder.Services.AddScoped<Audit>();

var app = builder.Build();

await Bootstrap.InitializeAsync(app.Services, dbProvider);

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles();
var downloads = Path.Combine(Path.GetFullPath(panel.DataDir), "downloads");
Directory.CreateDirectory(downloads);
app.UseStaticFiles(new StaticFileOptions
{
    RequestPath = "/downloads",
    FileProvider = new PhysicalFileProvider(downloads),
    // Linux agent binaries have no extension: serve them as plain bytes.
    ServeUnknownFileTypes = true,
    DefaultContentType = "application/octet-stream",
});
// Route only after static files: otherwise the SPA fallback ({*path:nonfile}) claims extensionless files first.
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapAuth();
app.MapUsers();
app.MapServers();
app.MapPlansAndPackages();
app.MapProvisioning();
app.MapGrpcService<AgentGatewayService>();
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
