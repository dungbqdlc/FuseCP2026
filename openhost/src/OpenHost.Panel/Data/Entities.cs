namespace OpenHost.Panel.Data;

public enum UserRole { Admin = 0, Reseller = 1, Customer = 2 }

/// <summary>
/// Users form a tree, as in SolidCP: admin owns resellers, resellers own customers
/// (and may own sub-resellers). A user may manage only their own subtree.
/// </summary>
public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Username { get; set; }
    public string? Email { get; set; }
    public required string PasswordHash { get; set; }
    public UserRole Role { get; set; }
    public Guid? ParentId { get; set; }
    public User? Parent { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum ServerStatus { Pending = 0, Online = 1, Offline = 2, Disabled = 3 }

/// <summary>A managed host running the OpenHost agent.</summary>
public class Server
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public string? Hostname { get; set; }
    /// <summary>"linux" or "windows", reported by the agent.</summary>
    public string? Os { get; set; }
    public string? OsDescription { get; set; }
    public string? AgentVersion { get; set; }
    public ServerStatus Status { get; set; } = ServerStatus.Pending;
    public DateTimeOffset? LastSeenAt { get; set; }
    /// <summary>Comma-separated job types the agent reported it can run.</summary>
    public string? Capabilities { get; set; }
    /// <summary>Comma-separated addresses reported by the agent; the first one is used for default DNS records.</summary>
    public string? IpAddresses { get; set; }

    /// <summary>SHA-256 thumbprint of the client certificate issued at enrollment.</summary>
    public string? CertificateThumbprint { get; set; }
    public string? EnrollmentTokenHash { get; set; }
    public DateTimeOffset? EnrollmentTokenExpiresAt { get; set; }

    public double? CpuPercent { get; set; }
    public long? MemoryTotalBytes { get; set; }
    public long? MemoryUsedBytes { get; set; }
    public long? DiskTotalBytes { get; set; }
    public long? DiskFreeBytes { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A template of limits, owned by an admin or reseller who sells it.</summary>
public class HostingPlan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public Guid OwnerId { get; set; }
    public User? Owner { get; set; }
    /// <summary>Main server for new packages: hosts every service kind not listed in <see cref="Services"/>.</summary>
    public Guid? ServerId { get; set; }
    public Server? Server { get; set; }
    /// <summary>Per-service placement, e.g. MySQL on a dedicated database server.</summary>
    public List<PlanService> Services { get; set; } = new();
    public List<PlanQuota> Quotas { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class PlanQuota
{
    public Guid PlanId { get; set; }
    public required string QuotaKey { get; set; }
    /// <summary>-1 = unlimited, 0 = disabled.</summary>
    public long Limit { get; set; }
}

/// <summary>Server that hosts one service kind (see ServiceKinds) for packages on a plan.</summary>
public class PlanService
{
    public Guid PlanId { get; set; }
    public required string Kind { get; set; }
    public Guid ServerId { get; set; }
    public Server? Server { get; set; }
}

/// <summary>Copied from the plan when the package is created, so later plan edits do not move live services.</summary>
public class PackageService
{
    public Guid PackageId { get; set; }
    public required string Kind { get; set; }
    public Guid ServerId { get; set; }
    public Server? Server { get; set; }
}

public enum PackageStatus { Active = 0, Suspended = 1, Cancelled = 2 }

/// <summary>A plan assigned to a customer: the space where their sites, databases, etc. live.</summary>
public class Package
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public Guid CustomerId { get; set; }
    public User? Customer { get; set; }
    public Guid PlanId { get; set; }
    public HostingPlan? Plan { get; set; }
    /// <summary>Main server; see <see cref="HostingPlan.ServerId"/>.</summary>
    public Guid? ServerId { get; set; }
    public Server? Server { get; set; }
    public List<PackageService> Services { get; set; } = new();
    public PackageStatus Status { get; set; } = PackageStatus.Active;
    public List<ServiceItem> Items { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum ItemStatus { Provisioning = 0, Active = 1, Failed = 2, Deleting = 3 }

/// <summary>
/// A provisioned resource inside a package: a website, database, DNS zone, FTP account...
/// (ItemType, Name) is unique across the panel, so two customers can never claim the same domain or database.
/// </summary>
public class ServiceItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PackageId { get; set; }
    public Package? Package { get; set; }
    /// <summary>E.g. a "web.domains" item belongs to its "web.sites" item.</summary>
    public Guid? ParentItemId { get; set; }
    public ItemStatus Status { get; set; } = ItemStatus.Provisioning;
    public string? Error { get; set; }
    /// <summary>Quota key this item counts against, e.g. "web.sites".</summary>
    public required string ItemType { get; set; }
    public required string Name { get; set; }
    public Guid? ServerId { get; set; }
    public string PropertiesJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum JobStatus { Pending = 0, Running = 1, Succeeded = 2, Failed = 3 }

/// <summary>Unit of work sent to an agent. The panel records desired work here first, then dispatches.</summary>
public class Job
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ServerId { get; set; }
    public Server? Server { get; set; }
    public required string Type { get; set; }
    /// <summary>JSON, or Data Protection ciphertext when <see cref="Sensitive"/>; wiped once the job ends.</summary>
    public string PayloadJson { get; set; } = "{}";
    /// <summary>Payload holds secrets (passwords).</summary>
    public bool Sensitive { get; set; }
    /// <summary>Item whose status follows this job.</summary>
    public Guid? ServiceItemId { get; set; }
    /// <summary>For delete jobs: remove the item (and its children) once the agent confirms.</summary>
    public bool DeletesItem { get; set; }
    public JobStatus Status { get; set; } = JobStatus.Pending;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public string? ResultJson { get; set; }
    public string? Error { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

public class AuditEntry
{
    public long Id { get; set; }
    public Guid? UserId { get; set; }
    public required string Action { get; set; }
    public string? Target { get; set; }
    public string? Details { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}
