using OpenHost.Panel.Data;

namespace OpenHost.Panel.Api;

public record LoginRequest(string Username, string Password);
public record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);

public record UserDto(Guid Id, string Username, string? Email, UserRole Role, Guid? ParentId, bool IsActive, DateTimeOffset CreatedAt)
{
    public static UserDto From(User u) => new(u.Id, u.Username, u.Email, u.Role, u.ParentId, u.IsActive, u.CreatedAt);
}
public record CreateUserRequest(string Username, string Password, string? Email, UserRole Role, Guid? ParentId);

public record ServerDto(Guid Id, string Name, string? Hostname, string? Os, string? OsDescription, string? AgentVersion,
    ServerStatus Status, DateTimeOffset? LastSeenAt, string[] Capabilities, double? CpuPercent,
    long? MemoryTotalBytes, long? MemoryUsedBytes, long? DiskTotalBytes, long? DiskFreeBytes, bool Enrolled,
    string[] Roles, string[] IpAddresses, bool AgentOutdated = false)
{
    /// <param name="latestAgent">Version of the agent the panel serves; marks older agents as outdated.</param>
    public static ServerDto From(Server s, string? latestAgent) => From(s) with
    {
        AgentOutdated = s.AgentVersion is not null && Contracts.AgentVersions.IsOlder(s.AgentVersion, latestAgent),
    };

    public static ServerDto From(Server s) => new(s.Id, s.Name, s.Hostname, s.Os, s.OsDescription, s.AgentVersion, s.Status,
        s.LastSeenAt, string.IsNullOrEmpty(s.Capabilities) ? [] : s.Capabilities.Split(','), s.CpuPercent,
        s.MemoryTotalBytes, s.MemoryUsedBytes, s.DiskTotalBytes, s.DiskFreeBytes, s.CertificateThumbprint is not null,
        Domain.ServiceKinds.RolesOf(s.Capabilities), (s.IpAddresses ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries));
}
public record CreateServerRequest(string Name);
public record EnrollmentTokenResponse(string Token, DateTimeOffset ExpiresAt, string LinuxInstallCommand, string WindowsInstallCommand);

public record EnrollRequest(string Token, string CsrPem);
public record EnrollResponse(Guid ServerId, string CertificatePem, string CaCertificatePem);

public record QuotaDto(string Key, long Limit);
public record PlanServiceDto(string Kind, Guid ServerId);
public record PlanDto(Guid Id, string Name, Guid OwnerId, Guid? ServerId, QuotaDto[] Quotas, PlanServiceDto[] Services)
{
    public static PlanDto From(HostingPlan p) => new(p.Id, p.Name, p.OwnerId, p.ServerId,
        p.Quotas.OrderBy(q => q.QuotaKey).Select(q => new QuotaDto(q.QuotaKey, q.Limit)).ToArray(),
        p.Services.OrderBy(s => s.Kind).Select(s => new PlanServiceDto(s.Kind, s.ServerId)).ToArray());
}
/// <param name="ServerId">Main server: hosts every service kind not listed in <paramref name="Services"/>.</param>
public record CreatePlanRequest(string Name, Guid? ServerId, QuotaDto[] Quotas, PlanServiceDto[]? Services = null);

public record PackageDto(Guid Id, string Name, Guid CustomerId, Guid PlanId, Guid? ServerId, PackageStatus Status, DateTimeOffset CreatedAt)
{
    public static PackageDto From(Package p) => new(p.Id, p.Name, p.CustomerId, p.PlanId, p.ServerId, p.Status, p.CreatedAt);
}
public record CreatePackageRequest(string Name, Guid CustomerId, Guid PlanId);
public record QuotaUsageDto(string Key, long Limit, long Used);

public record JobDto(Guid Id, Guid ServerId, string Type, JobStatus Status, int Attempts, string? ResultJson, string? Error,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt)
{
    public static JobDto From(Job j) => new(j.Id, j.ServerId, j.Type, j.Status, j.Attempts, j.ResultJson, j.Error, j.CreatedAt, j.StartedAt, j.FinishedAt);
}
public record CreateJobRequest(string Type, System.Text.Json.JsonElement? Payload);
